using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace cYo.Projects.ComicRack.Downloader
{
	// Files a downloaded comic archive into the library folder under a comic extension. A ZIP
	// holding other comic archives (a "pack") is unpacked into them.
	public static class ArchiveFiles
	{
		private static readonly string[] comicExtensions = { ".cbz", ".cbr", ".cb7", ".cbt", ".pdf", ".epub" };

		private static readonly string[] imageExtensions = { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".avif", ".jxl" };

		// Moves the file (or the archives in it) to folder; returns the saved paths
		public static List<string> Place(string file, string folder, string name, Action<string> log)
		{
			string ext = ExtensionOf(file);
			Directory.CreateDirectory(folder);
			List<string> saved = new List<string>();
			if (ext == ".cbz" && IsPack(file, out List<string> inner))
			{
				log?.Invoke($"{name}: a pack of {inner.Count} comics, unpacking them");
				using (ZipArchive zip = ZipFile.OpenRead(file))
				{
					foreach (ZipArchiveEntry entry in zip.Entries.Where(e => inner.Contains(e.FullName)))
					{
						string entryExt = Path.GetExtension(entry.Name).ToLowerInvariant();
						entryExt = entryExt == ".zip" ? ".cbz" : entryExt == ".rar" ? ".cbr" : entryExt == ".7z" ? ".cb7" : entryExt;
						string target = ComicPackager.UniquePath(Path.Combine(folder, ComicPackager.SafeFileName(Path.GetFileNameWithoutExtension(entry.Name))), entryExt);
						entry.ExtractToFile(target);
						saved.Add(target);
					}
				}
				File.Delete(file);
				return saved;
			}
			string path = ComicPackager.UniquePath(Path.Combine(folder, name), ext);
			File.Move(file, path);
			saved.Add(path);
			return saved;
		}

		// The comic extension for the file's content
		public static string ExtensionOf(string file)
		{
			byte[] head = new byte[512];
			int n;
			using (FileStream fs = File.OpenRead(file))
			{
				n = fs.Read(head, 0, head.Length);
			}
			if (n >= 4 && head[0] == 'P' && head[1] == 'K' && head[2] == 3 && head[3] == 4)
			{
				return ".cbz";
			}
			if (n >= 4 && head[0] == 'R' && head[1] == 'a' && head[2] == 'r' && head[3] == '!')
			{
				return ".cbr";
			}
			if (n >= 6 && head[0] == '7' && head[1] == 'z' && head[2] == 0xBC && head[3] == 0xAF && head[4] == 0x27 && head[5] == 0x1C)
			{
				return ".cb7";
			}
			if (n >= 4 && head[0] == '%' && head[1] == 'P' && head[2] == 'D' && head[3] == 'F')
			{
				return ".pdf";
			}
			if (n >= 262 && Encoding.ASCII.GetString(head, 257, 5) == "ustar")
			{
				return ".cbt";
			}
			string text = Encoding.UTF8.GetString(head, 0, n).TrimStart('﻿', ' ', '\r', '\n', '\t').ToLowerInvariant();
			if (text.StartsWith("<!doctype") || text.StartsWith("<html") || text.StartsWith("<head") || text.StartsWith("{"))
			{
				throw new InvalidDataException("the host sent a web page instead of the file (it may need to be opened in the browser)");
			}
			throw new InvalidDataException("the downloaded file is not a comic archive");
		}

		// A ZIP of comic archives rather than of images
		private static bool IsPack(string file, out List<string> inner)
		{
			inner = new List<string>();
			try
			{
				using (ZipArchive zip = ZipFile.OpenRead(file))
				{
					List<ZipArchiveEntry> entries = zip.Entries.Where(e => e.Length > 0).ToList();
					inner = entries.Where(e => comicExtensions.Concat(new[] { ".zip", ".rar", ".7z" }).Contains(Path.GetExtension(e.Name).ToLowerInvariant())).Select(e => e.FullName).ToList();
					int images = entries.Count(e => imageExtensions.Contains(Path.GetExtension(e.Name).ToLowerInvariant()));
					return inner.Count > 0 && images == 0;
				}
			}
			catch (InvalidDataException)
			{
				return false;
			}
		}
	}
}
