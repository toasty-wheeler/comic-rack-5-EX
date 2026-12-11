using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace cYo.Projects.ComicRack.Engine.IO
{
	/// <summary>
	/// Cloud drives synced to this PC (OneDrive, iCloud Drive, Dropbox, Google Drive, Box...), and
	/// their online-only files. Those files show up in Explorer but are only downloaded when they're
	/// read, so ComicRack leaves them alone until a book is opened: scanning a cloud folder doesn't
	/// download the whole library.
	/// </summary>
	public static class CloudFiles
	{
		public class CloudFolder
		{
			public string Name { get; set; }

			public string Path { get; set; }

			public override string ToString() => Name + " (" + Path + ")";
		}

		// FILE_ATTRIBUTE_OFFLINE, FILE_ATTRIBUTE_RECALL_ON_OPEN, FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS
		private const int OnlineOnlyAttributes = 0x1000 | 0x40000 | 0x400000;

		/// <summary>Don't download online-only files to read their information or make thumbnails.</summary>
		public static bool SkipOnlineOnlyFiles { get; set; } = true;

		private static readonly ConcurrentDictionary<string, Tuple<bool, DateTime>> recent = new ConcurrentDictionary<string, Tuple<bool, DateTime>>(StringComparer.OrdinalIgnoreCase);

		/// <summary>True if the file is in a cloud drive and not on this PC yet.</summary>
		public static bool IsOnlineOnly(string file)
		{
			if (string.IsNullOrEmpty(file))
			{
				return false;
			}
			try
			{
				return ((int)File.GetAttributes(file) & OnlineOnlyAttributes) != 0;
			}
			catch
			{
				return false;
			}
		}

		/// <summary>
		/// True if reading <paramref name="file"/> now would download it, and that should wait until
		/// the book is opened. Answers are kept for a few seconds, since views ask while they draw.
		/// </summary>
		public static bool ShouldWait(string file)
		{
			if (!SkipOnlineOnlyFiles || string.IsNullOrEmpty(file))
			{
				return false;
			}
			if (recent.TryGetValue(file, out Tuple<bool, DateTime> known) && (DateTime.UtcNow - known.Item2).TotalSeconds < 10)
			{
				return known.Item1;
			}
			bool wait = IsOnlineOnly(file);
			if (recent.Count > 20000)
			{
				recent.Clear();
			}
			recent[file] = Tuple.Create(wait, DateTime.UtcNow);
			return wait;
		}

		/// <summary>The cloud drives synced to this PC, with the folder each keeps its files in.</summary>
		public static List<CloudFolder> Find()
		{
			List<CloudFolder> found = new List<CloudFolder>();
			void Add(string name, string path)
			{
				try
				{
					if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
					{
						return;
					}
					path = System.IO.Path.GetFullPath(path).TrimEnd('\\');
					if (found.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)))
					{
						return;
					}
					found.Add(new CloudFolder { Name = name, Path = path });
				}
				catch
				{
				}
			}

			// Every app that uses Windows' cloud files (OneDrive, iCloud, Dropbox, Box, ...) registers its folders here
			try
			{
				string sid = WindowsIdentity.GetCurrent().User?.Value;
				using (RegistryKey roots = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager"))
				{
					foreach (string id in roots?.GetSubKeyNames() ?? new string[0])
					{
						using (RegistryKey root = roots.OpenSubKey(id))
						using (RegistryKey users = root?.OpenSubKey("UserSyncRoots"))
						{
							if (users == null)
							{
								continue;
							}
							string display = root.GetValue("DisplayNameResource") as string;
							string name = !string.IsNullOrEmpty(display) && !display.StartsWith("@") ? display : FriendlyName(id.Split('!')[0]);
							foreach (string user in users.GetValueNames())
							{
								if (sid == null || string.Equals(user, sid, StringComparison.OrdinalIgnoreCase))
								{
									Add(name, users.GetValue(user) as string);
								}
							}
						}
					}
				}
			}
			catch
			{
			}

			string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			Add("OneDrive", Environment.GetEnvironmentVariable("OneDriveConsumer"));
			Add("OneDrive", Environment.GetEnvironmentVariable("OneDriveCommercial"));
			Add("OneDrive", Environment.GetEnvironmentVariable("OneDrive"));
			foreach (string info in new[]
			{
				Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
				Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
			})
			{
				foreach (string path in DropboxPaths(System.IO.Path.Combine(info, "Dropbox", "info.json")))
				{
					Add("Dropbox", path);
				}
			}
			Add("iCloud Drive", System.IO.Path.Combine(home, "iCloudDrive"));
			Add("iCloud Drive", System.IO.Path.Combine(home, "iCloud Drive"));
			Add("Dropbox", System.IO.Path.Combine(home, "Dropbox"));
			Add("Google Drive", System.IO.Path.Combine(home, "Google Drive"));
			Add("Box", System.IO.Path.Combine(home, "Box"));
			Add("MEGA", System.IO.Path.Combine(home, "MEGA"));
			Add("Nextcloud", System.IO.Path.Combine(home, "Nextcloud"));
			// Google Drive and pCloud show up as drives of their own
			try
			{
				foreach (DriveInfo drive in DriveInfo.GetDrives())
				{
					if (!drive.IsReady)
					{
						continue;
					}
					string label = drive.VolumeLabel ?? string.Empty;
					if (label.IndexOf("Google Drive", StringComparison.OrdinalIgnoreCase) >= 0)
					{
						Add("Google Drive", System.IO.Path.Combine(drive.RootDirectory.FullName, "My Drive"));
						Add("Google Drive", System.IO.Path.Combine(drive.RootDirectory.FullName, "Shared drives"));
					}
					else if (label.IndexOf("pCloud", StringComparison.OrdinalIgnoreCase) >= 0)
					{
						Add("pCloud", drive.RootDirectory.FullName);
					}
				}
			}
			catch
			{
			}
			return found;
		}

		/// <summary>Reads the folders from Dropbox's info.json ({"personal": {"path": ...}, "business": ...}).</summary>
		public static IEnumerable<string> DropboxPaths(string infoFile)
		{
			string json;
			try
			{
				if (!File.Exists(infoFile))
				{
					yield break;
				}
				json = File.ReadAllText(infoFile);
			}
			catch
			{
				yield break;
			}
			foreach (Match m in Regex.Matches(json, "\"path\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\""))
			{
				yield return Regex.Unescape(m.Groups[1].Value);
			}
		}

		private static string FriendlyName(string provider)
		{
			switch (provider.ToLowerInvariant())
			{
				case "onedrive":
					return "OneDrive";
				case "icloud":
				case "iclouddrive":
					return "iCloud Drive";
				case "googledrive":
				case "drivefs":
					return "Google Drive";
				case "dropbox":
					return "Dropbox";
				case "box":
					return "Box";
				default:
					return provider;
			}
		}
	}
}
