/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using SafeExamBrowser.Logging.Contracts;
using SafeExamBrowser.Monitoring.Contracts.Integrity;

namespace SafeExamBrowser.Monitoring.Integrity
{
	/// <summary>
	/// Determines whether a module file is trustworthy. A module is trusted if it is located in the installation directory of SEB (whose
	/// integrity is verified separately by the integrity module), or if it carries a valid Authenticode signature (either embedded or via
	/// a system catalog, as is the case for most files of the operating system) of Microsoft or of a configured publisher. Modules with a
	/// valid signature of any other publisher are logged and, depending on the configuration, either accepted or rejected. Results are
	/// cached per file version.
	/// </summary>
	internal class ModuleTrustPolicy
	{
		private static readonly Regex MICROSOFT = new Regex(@"(^|,\s*)O=Microsoft Corporation(\s*,|$)", RegexOptions.IgnoreCase);
		private static readonly Guid WINTRUST_ACTION_GENERIC_VERIFY_V2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

		private readonly ConcurrentDictionary<string, Signature> cache;
		private readonly string installationDirectory;
		private readonly ILogger logger;
		private readonly string nativeImageDirectory;
		private readonly ConcurrentDictionary<string, bool> reported;

		private bool blockUntrustedPublishers;
		private IList<string> trustedPublishers;

		internal ModuleTrustPolicy(string installationDirectory, ILogger logger)
		{
			this.cache = new ConcurrentDictionary<string, Signature>(StringComparer.OrdinalIgnoreCase);
			this.installationDirectory = Normalize(installationDirectory);
			this.logger = logger;
			this.nativeImageDirectory = Normalize(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "assembly"));
			this.reported = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
			this.trustedPublishers = new List<string>();
		}

		internal void Configure(ScanOptions options)
		{
			blockUntrustedPublishers = options?.BlockUntrustedPublishers == true;
			trustedPublishers = options?.TrustedPublishers?.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList() ?? new List<string>();
		}

		/// <param name="mappedHeader">
		/// The header of the image as mapped in memory, if the file is loaded as image. Since a mapped file may be renamed and replaced by
		/// another file, its identity with the file at the given path is verified. An empty array indicates an inaccessible header.
		/// </param>
		internal bool IsTrusted(string path, byte[] mappedHeader = default)
		{
			if (string.IsNullOrWhiteSpace(path))
			{
				return false;
			}

			try
			{
				var file = new FileInfo(path);

				if (!file.Exists)
				{
					return false;
				}

				if (IsInInstallationDirectory(file.FullName) || IsNativeImage(file.FullName))
				{
					return true;
				}

				// The file is opened without write sharing, thus its content cannot change while its identity is determined and its signature is
				// verified. The cache key consists of the file identity and its update sequence number, which changes with every modification.
				using (var stream = OpenForVerification(file.FullName, out var isLocked))
				{
					if (mappedHeader != default && !IsSameImage(stream, mappedHeader))
					{
						logger.Warn($"Module '{file.FullName}' does not match the image loaded in memory!");

						return false;
					}

					var key = isLocked && TryGetVersion(stream.SafeFileHandle, out var version) ? version : default;
					var signature = key != default ? cache.GetOrAdd(key, _ => VerifySignature(file.FullName, stream)) : VerifySignature(file.FullName, stream);

					return signature.IsValid && (signature.IsMicrosoft || IsTrustedPublisher(signature) || AcceptUntrustedPublisher(key ?? file.FullName, file.FullName, signature));
				}
			}
			catch (Exception e)
			{
				logger.Error($"Failed to determine trust status of '{path}'!", e);

				return false;
			}
		}

		/// <summary>
		/// Compares the identifying fields of the PE headers (machine, number of sections, time stamp, entry point, image size and checksum),
		/// which the loader does not modify.
		/// </summary>
		private static bool IsSameImage(FileStream stream, byte[] mapped)
		{
			var file = new byte[mapped.Length];

			stream.Seek(0, SeekOrigin.Begin);

			var length = stream.Read(file, 0, file.Length);

			if (mapped.Length < 0x40 || length < 0x40)
			{
				return false;
			}

			var header = BitConverter.ToInt32(mapped, 0x3C);
			var fields = new[] { (4, 2), (6, 2), (8, 4), (24 + 16, 4), (24 + 56, 4), (24 + 64, 4) };

			if (header <= 0 || header + 24 + 68 > Math.Min(length, mapped.Length) || BitConverter.ToInt32(file, 0x3C) != header)
			{
				return false;
			}

			foreach (var (offset, size) in fields)
			{
				for (var index = header + offset; index < header + offset + size; index++)
				{
					if (file[index] != mapped[index])
					{
						return false;
					}
				}
			}

			return true;
		}

		/// <summary>
		/// Opens the file without write sharing. If another application currently has write access, the file is opened with write sharing
		/// and its verification result must not be cached.
		/// </summary>
		private static FileStream OpenForVerification(string path, out bool isLocked)
		{
			try
			{
				isLocked = true;

				return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
			}
			catch (IOException)
			{
				isLocked = false;

				return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			}
		}

		/// <summary>
		/// Determines an immutable version identifier of the file, consisting of the volume, the file identifier and the update sequence number
		/// of the change journal. Not available if the file system does not support a change journal.
		/// </summary>
		private static bool TryGetVersion(SafeHandle handle, out string version)
		{
			var input = new byte[] { 2, 0, 2, 0 };
			var record = new byte[1024];

			version = default;

			if (GetFileInformationByHandleEx(handle, FILE_ID_INFO_CLASS, out var id, Marshal.SizeOf<FILE_ID_INFO>()) &&
				DeviceIoControl(handle, FSCTL_READ_FILE_USN_DATA, input, input.Length, record, record.Length, out var size, IntPtr.Zero) && size >= 32)
			{
				var usn = BitConverter.ToInt64(record, 24);

				if (usn > 0)
				{
					version = $"{id.VolumeSerialNumber:X}|{id.FileIdLow:X16}{id.FileIdHigh:X16}|{usn}";
				}
			}

			return version != default;
		}

		private bool AcceptUntrustedPublisher(string key, string path, Signature signature)
		{
			var block = blockUntrustedPublishers;

			if (reported.TryAdd($"{key}|{block}", true))
			{
				var action = block ? "it is thus not trusted" : "it is accepted, as untrusted publishers are not blocked";

				logger.Warn($"Module '{path}' is signed by '{signature.Publisher}' (thumbprint {signature.Thumbprint}), which is not a trusted publisher - {action}.");
			}

			return !block;
		}

		private bool IsTrustedPublisher(Signature signature)
		{
			return trustedPublishers.Any(p =>
				p.Equals(signature.Publisher, StringComparison.OrdinalIgnoreCase) ||
				p.Equals(signature.Organization, StringComparison.OrdinalIgnoreCase) ||
				p.Replace(" ", string.Empty).Equals(signature.Thumbprint, StringComparison.OrdinalIgnoreCase));
		}

		/// <summary>
		/// Native images of .NET Framework assemblies are generated locally by the native image service (which runs with system privileges)
		/// and are thus never signed. Their directory is only writable for administrators.
		/// </summary>
		private bool IsNativeImage(string path)
		{
			var directory = Normalize(Path.GetDirectoryName(path));
			var isNativeImageFile = path.EndsWith(".ni.dll", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".ni.exe", StringComparison.OrdinalIgnoreCase);
			var isInNativeImageDirectory = directory.StartsWith(nativeImageDirectory, StringComparison.OrdinalIgnoreCase)
				&& directory.Substring(nativeImageDirectory.Length).StartsWith("NativeImages_", StringComparison.OrdinalIgnoreCase);

			return isNativeImageFile && isInNativeImageDirectory;
		}

		private bool IsInInstallationDirectory(string path)
		{
			return installationDirectory != default && Normalize(Path.GetDirectoryName(path)).StartsWith(installationDirectory, StringComparison.OrdinalIgnoreCase);
		}

		private string Normalize(string directory)
		{
			return string.IsNullOrWhiteSpace(directory) ? default : Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
		}

		/// <summary>
		/// Files of drivers are often signed by their vendor and additionally by Microsoft via a catalog (hardware certification), in which
		/// case the catalog signature takes precedence.
		/// </summary>
		private Signature VerifySignature(string path, FileStream stream)
		{
			var signature = VerifyEmbeddedSignature(path, stream);

			if (!signature.IsValid || !signature.IsMicrosoft)
			{
				var catalog = VerifyCatalogSignature(path, stream);

				if (catalog.IsValid && (catalog.IsMicrosoft || !signature.IsValid))
				{
					signature = catalog;
				}
			}

			if (!signature.IsValid)
			{
				logger.Warn($"Module '{path}' does not have a valid code signature!");
			}

			return signature;
		}

		private Signature VerifyEmbeddedSignature(string path, FileStream stream)
		{
			var fileInfo = new WINTRUST_FILE_INFO
			{
				cbStruct = (uint) Marshal.SizeOf<WINTRUST_FILE_INFO>(),
				hFile = stream.SafeFileHandle.DangerousGetHandle(),
				pcwszFilePath = path
			};
			var fileInfoPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
			var marshalled = false;

			try
			{
				stream.Seek(0, SeekOrigin.Begin);
				Marshal.StructureToPtr(fileInfo, fileInfoPointer, false);
				marshalled = true;

				return Verify(WTD_CHOICE_FILE, fileInfoPointer);
			}
			finally
			{
				if (marshalled)
				{
					Marshal.DestroyStructure<WINTRUST_FILE_INFO>(fileInfoPointer);
				}

				Marshal.FreeHGlobal(fileInfoPointer);
			}
		}

		private Signature VerifyCatalogSignature(string path, FileStream stream)
		{
			var signature = VerifyCatalogSignature(path, stream, "SHA256");

			return signature.IsValid ? signature : VerifyCatalogSignature(path, stream, default);
		}

		private Signature VerifyCatalogSignature(string path, FileStream stream, string algorithm)
		{
			var signature = Signature.Invalid;

			if (!CryptCATAdminAcquireContext2(out var context, IntPtr.Zero, algorithm, IntPtr.Zero, 0))
			{
				return signature;
			}

			try
			{
				var handle = stream.SafeFileHandle.DangerousGetHandle();
				var size = 0;

				stream.Seek(0, SeekOrigin.Begin);
				CryptCATAdminCalcHashFromFileHandle2(context, handle, ref size, null, 0);

				if (size > 0)
				{
					var hash = new byte[size];

					stream.Seek(0, SeekOrigin.Begin);

					if (CryptCATAdminCalcHashFromFileHandle2(context, handle, ref size, hash, 0))
					{
						signature = VerifyCatalogSignature(context, path, hash);
					}
				}
			}
			finally
			{
				CryptCATAdminReleaseContext(context, 0);
			}

			return signature;
		}

		private Signature VerifyCatalogSignature(IntPtr context, string path, byte[] hash)
		{
			var signature = Signature.Invalid;
			var catalog = CryptCATAdminEnumCatalogFromHash(context, hash, (uint) hash.Length, 0, IntPtr.Zero);

			if (catalog == IntPtr.Zero)
			{
				return signature;
			}

			try
			{
				var catalogInfo = new CATALOG_INFO { cbStruct = (uint) Marshal.SizeOf<CATALOG_INFO>() };

				if (CryptCATCatalogInfoFromContext(catalog, ref catalogInfo, 0))
				{
					var memberTag = BitConverter.ToString(hash).Replace("-", string.Empty);
					var hashPointer = Marshal.AllocHGlobal(hash.Length);
					var info = new WINTRUST_CATALOG_INFO
					{
						cbStruct = (uint) Marshal.SizeOf<WINTRUST_CATALOG_INFO>(),
						pcwszCatalogFilePath = catalogInfo.wszCatalogFile,
						pcwszMemberFilePath = path,
						pcwszMemberTag = memberTag,
						pbCalculatedFileHash = hashPointer,
						cbCalculatedFileHash = (uint) hash.Length,
						hCatAdmin = context
					};
					var infoPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_CATALOG_INFO>());
					var marshalled = false;

					try
					{
						Marshal.Copy(hash, 0, hashPointer, hash.Length);
						Marshal.StructureToPtr(info, infoPointer, false);
						marshalled = true;
						signature = Verify(WTD_CHOICE_CATALOG, infoPointer);
					}
					finally
					{
						if (marshalled)
						{
							Marshal.DestroyStructure<WINTRUST_CATALOG_INFO>(infoPointer);
						}

						Marshal.FreeHGlobal(infoPointer);
						Marshal.FreeHGlobal(hashPointer);
					}
				}
			}
			finally
			{
				CryptCATAdminReleaseCatalogContext(context, catalog, 0);
			}

			return signature;
		}

		private Signature Verify(uint choice, IntPtr info)
		{
			var action = WINTRUST_ACTION_GENERIC_VERIFY_V2;
			var data = new WINTRUST_DATA
			{
				cbStruct = (uint) Marshal.SizeOf<WINTRUST_DATA>(),
				dwUIChoice = WTD_UI_NONE,
				fdwRevocationChecks = WTD_REVOKE_NONE,
				dwUnionChoice = choice,
				pInfo = info,
				dwStateAction = WTD_STATEACTION_VERIFY,
				dwProvFlags = WTD_CACHE_ONLY_URL_RETRIEVAL
			};
			var result = WinVerifyTrust(INVALID_HANDLE, ref action, ref data);

			var signature = result == 0 ? ReadSigner(data.hWVTStateData) : Signature.Invalid;

			data.dwStateAction = WTD_STATEACTION_CLOSE;
			WinVerifyTrust(INVALID_HANDLE, ref action, ref data);

			return signature;
		}

		/// <summary>
		/// Reads the certificate chain of the primary signer from the verification state. The memory layout of <c>CRYPT_PROVIDER_SGNR</c>
		/// (pointer to the chain at offset 16) and <c>CRYPT_PROVIDER_CERT</c> (certificate context after the size field) is identical for
		/// 32-bit and 64-bit processes, apart from the pointer alignment.
		/// </summary>
		private Signature ReadSigner(IntPtr state)
		{
			try
			{
				var provider = WTHelperProvDataFromStateData(state);
				var signer = provider != IntPtr.Zero ? WTHelperGetProvSignerFromChain(provider, 0, false, 0) : IntPtr.Zero;

				if (signer != IntPtr.Zero)
				{
					var count = Marshal.ReadInt32(signer, 12);
					var chain = Marshal.ReadIntPtr(signer, 16);

					if (count > 0 && chain != IntPtr.Zero)
					{
						var stride = Marshal.ReadInt32(chain);
						var leaf = new X509Certificate2(Marshal.ReadIntPtr(chain, IntPtr.Size));
						var issuer = count > 1 ? new X509Certificate2(Marshal.ReadIntPtr(chain + stride, IntPtr.Size)) : default;

						return new Signature
						{
							IsMicrosoft = MICROSOFT.IsMatch(leaf.Subject) && issuer != default && MICROSOFT.IsMatch(issuer.Subject),
							IsValid = true,
							Organization = GetAttribute(leaf, "O"),
							Publisher = leaf.GetNameInfo(X509NameType.SimpleName, false),
							Thumbprint = leaf.Thumbprint
						};
					}
				}
			}
			catch (Exception e)
			{
				logger.Error("Failed to read the signer of a valid code signature!", e);
			}

			return new Signature { IsValid = true, Publisher = "<unknown>", Thumbprint = "<unknown>" };
		}

		private static string GetAttribute(X509Certificate2 certificate, string name)
		{
			var match = Regex.Match(certificate.Subject, $@"(^|,\s*){name}=(""(?<value>[^""]*)""|(?<value>[^,]*))");

			return match.Success ? match.Groups["value"].Value.Trim() : default;
		}

		private struct Signature
		{
			internal static readonly Signature Invalid = default;

			internal bool IsMicrosoft { get; set; }
			internal bool IsValid { get; set; }
			internal string Organization { get; set; }
			internal string Publisher { get; set; }
			internal string Thumbprint { get; set; }
		}

		private const int FILE_ID_INFO_CLASS = 18;
		private const uint FSCTL_READ_FILE_USN_DATA = 0x000900EB;
		private const uint WTD_CACHE_ONLY_URL_RETRIEVAL = 0x1000;
		private const uint WTD_CHOICE_CATALOG = 2;
		private const uint WTD_CHOICE_FILE = 1;
		private const uint WTD_REVOKE_NONE = 0;
		private const uint WTD_STATEACTION_CLOSE = 2;
		private const uint WTD_STATEACTION_VERIFY = 1;
		private const uint WTD_UI_NONE = 2;

		private static readonly IntPtr INVALID_HANDLE = new IntPtr(-1);

		[StructLayout(LayoutKind.Sequential)]
		private struct FILE_ID_INFO
		{
			public ulong VolumeSerialNumber;
			public ulong FileIdLow;
			public ulong FileIdHigh;
		}

		[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
		private struct CATALOG_INFO
		{
			public uint cbStruct;
			[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
			public string wszCatalogFile;
		}

		[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
		private struct WINTRUST_CATALOG_INFO
		{
			public uint cbStruct;
			public uint dwCatalogVersion;
			public string pcwszCatalogFilePath;
			public string pcwszMemberTag;
			public string pcwszMemberFilePath;
			public IntPtr hMemberFile;
			public IntPtr pbCalculatedFileHash;
			public uint cbCalculatedFileHash;
			public IntPtr pcCatalogContext;
			public IntPtr hCatAdmin;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct WINTRUST_DATA
		{
			public uint cbStruct;
			public IntPtr pPolicyCallbackData;
			public IntPtr pSIPClientData;
			public uint dwUIChoice;
			public uint fdwRevocationChecks;
			public uint dwUnionChoice;
			public IntPtr pInfo;
			public uint dwStateAction;
			public IntPtr hWVTStateData;
			public IntPtr pwszURLReference;
			public uint dwProvFlags;
			public uint dwUIContext;
			public IntPtr pSignatureSettings;
		}

		[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
		private struct WINTRUST_FILE_INFO
		{
			public uint cbStruct;
			public string pcwszFilePath;
			public IntPtr hFile;
			public IntPtr pgKnownSubject;
		}

		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern bool DeviceIoControl(SafeHandle hDevice, uint dwIoControlCode, byte[] lpInBuffer, int nInBufferSize, byte[] lpOutBuffer, int nOutBufferSize, out int lpBytesReturned, IntPtr lpOverlapped);

		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern bool GetFileInformationByHandleEx(SafeHandle hFile, int FileInformationClass, out FILE_ID_INFO lpFileInformation, int dwBufferSize);

		[DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		private static extern bool CryptCATAdminAcquireContext2(out IntPtr phCatAdmin, IntPtr pgSubsystem, string pwszHashAlgorithm, IntPtr pStrongHashPolicy, uint dwFlags);

		[DllImport("wintrust.dll", SetLastError = true)]
		private static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr hCatAdmin, IntPtr hFile, ref int pcbHash, byte[] pbHash, uint dwFlags);

		[DllImport("wintrust.dll", SetLastError = true)]
		private static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr hCatAdmin, byte[] pbHash, uint cbHash, uint dwFlags, IntPtr phPrevCatInfo);

		[DllImport("wintrust.dll", SetLastError = true)]
		private static extern bool CryptCATAdminReleaseCatalogContext(IntPtr hCatAdmin, IntPtr hCatInfo, uint dwFlags);

		[DllImport("wintrust.dll", SetLastError = true)]
		private static extern bool CryptCATAdminReleaseContext(IntPtr hCatAdmin, uint dwFlags);

		[DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
		private static extern bool CryptCATCatalogInfoFromContext(IntPtr hCatInfo, ref CATALOG_INFO psCatInfo, uint dwFlags);

		[DllImport("wintrust.dll")]
		private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr pProvData, uint idxSigner, bool fCounterSigner, uint idxCounterSigner);

		[DllImport("wintrust.dll")]
		private static extern IntPtr WTHelperProvDataFromStateData(IntPtr hStateData);

		[DllImport("wintrust.dll", SetLastError = true)]
		private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);
	}
}
