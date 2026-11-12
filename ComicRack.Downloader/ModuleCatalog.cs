using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace cYo.Projects.ComicRack.Downloader
{
	public class SiteInfo
	{
		public string Domain { get; set; }

		public string Name { get; set; }

		public string ModuleFile { get; set; }

		public bool Adult { get; set; }
	}

	// Indexes the HDoujin Lua modules by the domains they register. The index is built by
	// scanning the source for Domains.Add(...) so no script has to run until a download starts.
	public class ModuleCatalog
	{
		private static readonly Regex domainRegex = new Regex(@"Domains\s*[.:]\s*Add\s*\(\s*(['""])([^'""]+)\1(?:\s*,\s*(['""])([^'""]*)\3)?", RegexOptions.Compiled);

		private static readonly Regex nameRegex = new Regex(@"module\.Name\s*=\s*(['""])([^'""]+)\1", RegexOptions.Compiled);

		private static readonly Regex adultRegex = new Regex(@"module\.Adult\s*=\s*true", RegexOptions.Compiled);

		private readonly List<SiteInfo> sites = new List<SiteInfo>();

		private readonly Dictionary<string, string> modulesByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		public IReadOnlyList<string> Folders { get; }

		public IReadOnlyList<SiteInfo> Sites => sites;

		public string GenericModuleFile { get; private set; }

		// Earlier folders win, so a user folder with updated modules overrides the bundled ones
		public ModuleCatalog(params string[] folders)
		{
			Folders = folders.Where(f => !string.IsNullOrEmpty(f) && Directory.Exists(f)).ToList();
			Load();
		}

		// patches\<Name>.lua replaces lua\<Name>.lua while that module is still the exact upstream
		// version the patch was made for (first line: "-- patches: <sha256>"). Once upstream changes
		// the module (e.g. fixes it themselves) and the modules are updated, the upstream file is used.
		private static readonly Regex patchRegex = new Regex(@"^--\s*patches:\s*([0-9a-fA-F]{64})", RegexOptions.Compiled);

		private readonly Dictionary<string, (string Hash, string File)> patches = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);

		private void LoadPatches()
		{
			foreach (string folder in Folders)
			{
				string patchFolder = Path.Combine(folder, "patches");
				if (!Directory.Exists(patchFolder))
				{
					continue;
				}
				foreach (string file in Directory.GetFiles(patchFolder, "*.lua"))
				{
					string name = Path.GetFileNameWithoutExtension(file);
					if (patches.ContainsKey(name))
					{
						continue;
					}
					try
					{
						using (StreamReader reader = new StreamReader(file))
						{
							Match m = patchRegex.Match(reader.ReadLine() ?? string.Empty);
							if (m.Success)
							{
								patches[name] = (m.Groups[1].Value.ToLowerInvariant(), file);
							}
						}
					}
					catch (IOException)
					{
					}
				}
			}
		}

		// SHA-256 of the text with line endings normalized, so a CRLF checkout matches the upstream LF file
		public static string SourceHash(string source)
		{
			using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
			{
				byte[] hash = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(source.Replace("\r\n", "\n").TrimStart('﻿')));
				return string.Concat(hash.Select(b => b.ToString("x2")));
			}
		}

		private void Load()
		{
			LoadPatches();
			foreach (string folder in Folders)
			{
				if (GenericModuleFile == null && File.Exists(Path.Combine(folder, "Generic.lua")))
				{
					GenericModuleFile = Path.Combine(folder, "Generic.lua");
				}
				string luaFolder = Directory.Exists(Path.Combine(folder, "lua")) ? Path.Combine(folder, "lua") : folder;
				foreach (string luaFile in Directory.GetFiles(luaFolder, "*.lua", SearchOption.AllDirectories))
				{
					string file = luaFile;
					string name = Path.GetFileNameWithoutExtension(file);
					if (modulesByName.ContainsKey(name) || name.Equals("Generic", StringComparison.OrdinalIgnoreCase))
					{
						continue;
					}
					string source;
					try
					{
						source = File.ReadAllText(file);
						if (patches.TryGetValue(name, out var patch) && SourceHash(source) == patch.Hash)
						{
							file = patch.File;
							source = File.ReadAllText(file);
						}
					}
					catch (IOException)
					{
						continue;
					}
					modulesByName[name] = file;
					if (source.TrimStart('﻿', ' ', '\r', '\n').StartsWith("DoEncryptedString", StringComparison.Ordinal))
					{
						encryptedModules.Add(name);
					}
					string moduleName = nameRegex.Match(source) is Match nm && nm.Success ? nm.Groups[2].Value : name;
					bool adult = adultRegex.IsMatch(source);
					foreach (Match m in domainRegex.Matches(source))
					{
						sites.Add(new SiteInfo
						{
							Domain = m.Groups[2].Value.Trim().ToLowerInvariant(),
							Name = m.Groups[4].Success && m.Groups[4].Value.Length > 0 ? m.Groups[4].Value : moduleName,
							ModuleFile = file,
							Adult = adult
						});
					}
				}
			}
			sites.Sort((a, b) => string.Compare(a.Domain, b.Domain, StringComparison.OrdinalIgnoreCase));
		}

		// Modules whose code is encrypted (needs HDoujin Downloader's closed source); their domains are unknown
		private readonly List<string> encryptedModules = new List<string>();

		// Guesses the encrypted module for a URL by name (hitomi.la -> Hitomi, mangafire.to -> MangaFire)
		public string FindEncryptedModule(string url)
		{
			string Letters(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
			string host = StripWww(UrlUtility.Host(url).ToLowerInvariant());
			string[] labels = host.Split('.');
			if (labels.Length < 2)
			{
				return null;
			}
			string label = Letters(labels[labels.Length - 2]);
			return encryptedModules.FirstOrDefault(m => Letters(m) == label);
		}

		public string FindModuleFile(string name)
		{
			name = Path.GetFileNameWithoutExtension(name ?? string.Empty);
			return modulesByName.TryGetValue(name, out string file) ? file : null;
		}

		private static string StripWww(string host)
		{
			return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host.Substring(4) : host;
		}

		// Most specific domain match first (e.g. "es.3hentai.net" before "3hentai.net")
		public IEnumerable<SiteInfo> FindSites(string url)
		{
			string host = StripWww(UrlUtility.Host(url).ToLowerInvariant());
			if (host.Length == 0)
			{
				return Enumerable.Empty<SiteInfo>();
			}
			return sites.Where(s =>
			{
				string d = StripWww(s.Domain);
				return host == d || host.EndsWith("." + d, StringComparison.Ordinal);
			}).OrderByDescending(s => s.Domain.Length).ToList();
		}

		public SiteInfo FindSite(string url)
		{
			return FindSites(url).FirstOrDefault();
		}
	}
}
