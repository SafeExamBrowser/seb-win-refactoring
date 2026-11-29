/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using SafeExamBrowser.Logging.Contracts;

namespace SafeExamBrowser.Monitoring.Integrity
{
	/// <summary>
	/// Determines whether a module file is trustworthy. A module is trusted if it is located in the installation directory of SEB (whose
	/// integrity is verified separately by the integrity module), or if it carries a valid Authenticode signature (either embedded or via
	/// a system catalog, as is the case for most files of the operating system). Results are cached per file version.
	/// </summary>
	internal class ModuleTrustPolicy
	{
		private static readonly Guid WINTRUST_ACTION_GENERIC_VERIFY_V2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

		private readonly ConcurrentDictionary<string, bool> cache;
		private readonly string installationDirectory;
		private readonly ILogger logger;
		private readonly string nativeImageDirectory;

		internal ModuleTrustPolicy(string installationDirectory, ILogger logger)
		{
			this.cache = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
			this.installationDirectory = Normalize(installationDirectory);
			this.logger = logger;
			this.nativeImageDirectory = Normalize(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "assembly"));
		}

		internal bool IsTrusted(string path)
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

				var key = $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";

				return cache.GetOrAdd(key, _ => VerifySignature(file.FullName));
			}
			catch (Exception e)
			{
				logger.Error($"Failed to determine trust status of '{path}'!", e);

				return false;
			}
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

		private bool VerifySignature(string path)
		{
			var valid = VerifyEmbeddedSignature(path) || VerifyCatalogSignature(path);

			if (!valid)
			{
				logger.Warn($"Module '{path}' does not have a valid code signature!");
			}

			return valid;
		}

		private bool VerifyEmbeddedSignature(string path)
		{
			var fileInfo = new WINTRUST_FILE_INFO
			{
				cbStruct = (uint) Marshal.SizeOf<WINTRUST_FILE_INFO>(),
				pcwszFilePath = path
			};
			var fileInfoPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());

			try
			{
				Marshal.StructureToPtr(fileInfo, fileInfoPointer, false);

				return Verify(WTD_CHOICE_FILE, fileInfoPointer);
			}
			finally
			{
				Marshal.FreeHGlobal(fileInfoPointer);
			}
		}

		private bool VerifyCatalogSignature(string path)
		{
			return VerifyCatalogSignature(path, "SHA256") || VerifyCatalogSignature(path, default);
		}

		private bool VerifyCatalogSignature(string path, string algorithm)
		{
			var valid = false;

			if (!CryptCATAdminAcquireContext2(out var context, IntPtr.Zero, algorithm, IntPtr.Zero, 0))
			{
				return false;
			}

			try
			{
				using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
				{
					var handle = stream.SafeFileHandle.DangerousGetHandle();
					var size = 0;

					CryptCATAdminCalcHashFromFileHandle2(context, handle, ref size, null, 0);

					if (size > 0)
					{
						var hash = new byte[size];

						if (CryptCATAdminCalcHashFromFileHandle2(context, handle, ref size, hash, 0))
						{
							valid = VerifyCatalogSignature(context, path, hash);
						}
					}
				}
			}
			finally
			{
				CryptCATAdminReleaseContext(context, 0);
			}

			return valid;
		}

		private bool VerifyCatalogSignature(IntPtr context, string path, byte[] hash)
		{
			var valid = false;
			var catalog = CryptCATAdminEnumCatalogFromHash(context, hash, (uint) hash.Length, 0, IntPtr.Zero);

			if (catalog == IntPtr.Zero)
			{
				return false;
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

					try
					{
						Marshal.Copy(hash, 0, hashPointer, hash.Length);
						Marshal.StructureToPtr(info, infoPointer, false);
						valid = Verify(WTD_CHOICE_CATALOG, infoPointer);
					}
					finally
					{
						Marshal.FreeHGlobal(infoPointer);
						Marshal.FreeHGlobal(hashPointer);
					}
				}
			}
			finally
			{
				CryptCATAdminReleaseCatalogContext(context, catalog, 0);
			}

			return valid;
		}

		private bool Verify(uint choice, IntPtr info)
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

			data.dwStateAction = WTD_STATEACTION_CLOSE;
			WinVerifyTrust(INVALID_HANDLE, ref action, ref data);

			return result == 0;
		}

		private const uint WTD_CACHE_ONLY_URL_RETRIEVAL = 0x1000;
		private const uint WTD_CHOICE_CATALOG = 2;
		private const uint WTD_CHOICE_FILE = 1;
		private const uint WTD_REVOKE_NONE = 0;
		private const uint WTD_STATEACTION_CLOSE = 2;
		private const uint WTD_STATEACTION_VERIFY = 1;
		private const uint WTD_UI_NONE = 2;

		private static readonly IntPtr INVALID_HANDLE = new IntPtr(-1);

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

		[DllImport("wintrust.dll", SetLastError = true)]
		private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);
	}
}
