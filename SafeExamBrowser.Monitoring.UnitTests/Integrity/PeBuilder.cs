/*
 * Copyright (c) 2026 ETH Zürich, IT Services
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SafeExamBrowser.Monitoring.UnitTests.Integrity
{
	/// <summary>
	/// Builds minimal portable executable images for the verification of the image parser. The layout is: DOS header, PE header, optional
	/// header (with data directories), section table, section data starting at file offset 0x400.
	/// </summary>
	internal class PeBuilder
	{
		internal const uint CODE = 0x60000020;
		internal const uint DATA = 0x40000040;
		internal const int HEADER = 0x80;

		private readonly IList<Section> sections = new List<Section>();

		internal ulong ImageBase { get; set; } = 0x10000000;
		internal bool Is64Bit { get; set; } = true;
		internal int? DirectoryCount { get; set; }
		internal int? OptionalHeaderSize { get; set; }
		internal int? DeclaredSectionCount { get; set; }
		internal int? Truncate { get; set; }
		internal uint? RelocationRva { get; set; }
		internal uint? LoadConfigRva { get; set; }

		internal int FixedOptionalHeaderSize => Is64Bit ? 112 : 96;

		internal PeBuilder AddSection(string name, uint rva, byte[] data, uint characteristics, uint? virtualSize = default)
		{
			sections.Add(new Section { Characteristics = characteristics, Data = data, Name = name, Rva = rva, VirtualSize = virtualSize ?? (uint) data.Length });

			return this;
		}

		internal PeBuilder AddCode(uint rva, byte[] code, uint? virtualSize = default)
		{
			return AddSection(".text", rva, code, CODE, virtualSize);
		}

		/// <summary>
		/// Adds a section with base relocations (one block) for the given page and entries (offset within the page, relocation type).
		/// </summary>
		internal PeBuilder AddRelocations(uint rva, uint page, params (ushort Offset, ushort Type)[] entries)
		{
			var data = new List<byte>();

			data.AddRange(BitConverter.GetBytes(page));
			data.AddRange(BitConverter.GetBytes((uint) (8 + entries.Length * 2)));

			foreach (var (offset, type) in entries)
			{
				data.AddRange(BitConverter.GetBytes((ushort) ((type << 12) | offset)));
			}

			RelocationRva = rva;

			return AddSection(".reloc", rva, data.ToArray(), DATA);
		}

		/// <summary>
		/// Adds a load configuration directory with the given control flow guard check and dispatch pointers.
		/// </summary>
		internal PeBuilder AddLoadConfiguration(uint rva, ulong check, ulong dispatch)
		{
			var pointer = Is64Bit ? 8 : 4;
			var checkOffset = Is64Bit ? 0x70 : 0x48;
			var dispatchOffset = Is64Bit ? 0x78 : 0x4C;
			var data = new byte[dispatchOffset + pointer];

			Array.Copy(BitConverter.GetBytes((uint) data.Length), 0, data, 0, 4);
			Array.Copy(BitConverter.GetBytes(check), 0, data, checkOffset, pointer);
			Array.Copy(BitConverter.GetBytes(dispatch), 0, data, dispatchOffset, pointer);
			LoadConfigRva = rva;

			return AddSection(".rdata", rva, data, DATA);
		}

		internal byte[] Build()
		{
			var directoryCount = DirectoryCount ?? 16;
			var optionalHeaderSize = OptionalHeaderSize ?? FixedOptionalHeaderSize + directoryCount * 8;
			var optional = HEADER + 24;
			var sectionTable = optional + optionalHeaderSize;
			var dataStart = Math.Max(0x400, (sectionTable + sections.Count * 40 + 0x1FF) & ~0x1FF);
			var raw = new List<(Section Section, int Offset)>();
			var size = dataStart;

			foreach (var section in sections)
			{
				raw.Add((section, size));
				size += (section.Data.Length + 0x1FF) & ~0x1FF;
			}

			var file = new byte[size];

			file[0] = (byte) 'M';
			file[1] = (byte) 'Z';
			Array.Copy(BitConverter.GetBytes(HEADER), 0, file, 0x3C, 4);
			Array.Copy(BitConverter.GetBytes(0x00004550u), 0, file, HEADER, 4);
			Array.Copy(BitConverter.GetBytes((ushort) (Is64Bit ? 0x8664 : 0x14C)), 0, file, HEADER + 4, 2);
			Array.Copy(BitConverter.GetBytes((ushort) (DeclaredSectionCount ?? sections.Count)), 0, file, HEADER + 6, 2);
			Array.Copy(BitConverter.GetBytes((ushort) optionalHeaderSize), 0, file, HEADER + 20, 2);
			Array.Copy(BitConverter.GetBytes((ushort) (Is64Bit ? 0x20B : 0x10B)), 0, file, optional, 2);

			if (Is64Bit)
			{
				Array.Copy(BitConverter.GetBytes(ImageBase), 0, file, optional + 24, 8);
			}
			else
			{
				Array.Copy(BitConverter.GetBytes((uint) ImageBase), 0, file, optional + 28, 4);
			}

			var countOffset = optional + (Is64Bit ? 108 : 92);
			var directories = optional + FixedOptionalHeaderSize;

			// The data directories are only written if they are present in the header, regardless of what is declared.
			if (countOffset + 4 <= file.Length)
			{
				Array.Copy(BitConverter.GetBytes((uint) directoryCount), 0, file, countOffset, 4);
			}

			if (RelocationRva.HasValue && directories + 5 * 8 + 8 <= sectionTable)
			{
				Array.Copy(BitConverter.GetBytes(RelocationRva.Value), 0, file, directories + 5 * 8, 4);
				Array.Copy(BitConverter.GetBytes(0x100u), 0, file, directories + 5 * 8 + 4, 4);
			}

			if (LoadConfigRva.HasValue && directories + 10 * 8 + 8 <= sectionTable)
			{
				Array.Copy(BitConverter.GetBytes(LoadConfigRva.Value), 0, file, directories + 10 * 8, 4);
			}

			for (var index = 0; index < raw.Count; index++)
			{
				var (section, offset) = raw[index];
				var entry = sectionTable + index * 40;

				Array.Copy(Encoding.ASCII.GetBytes(section.Name), 0, file, entry, Math.Min(8, section.Name.Length));
				Array.Copy(BitConverter.GetBytes(section.VirtualSize), 0, file, entry + 8, 4);
				Array.Copy(BitConverter.GetBytes(section.Rva), 0, file, entry + 12, 4);
				Array.Copy(BitConverter.GetBytes((uint) section.Data.Length), 0, file, entry + 16, 4);
				Array.Copy(BitConverter.GetBytes((uint) offset), 0, file, entry + 20, 4);
				Array.Copy(BitConverter.GetBytes(section.Characteristics), 0, file, entry + 36, 4);
				Array.Copy(section.Data, 0, file, offset, section.Data.Length);
			}

			if (Truncate.HasValue)
			{
				Array.Resize(ref file, Truncate.Value);
			}

			return file;
		}

		internal string Save()
		{
			var path = Path.Combine(Path.GetTempPath(), $"seb-pe-{Guid.NewGuid():N}.bin");

			File.WriteAllBytes(path, Build());

			return path;
		}

		private class Section
		{
			internal uint Characteristics { get; set; }
			internal byte[] Data { get; set; }
			internal string Name { get; set; }
			internal uint Rva { get; set; }
			internal uint VirtualSize { get; set; }
		}
	}
}
