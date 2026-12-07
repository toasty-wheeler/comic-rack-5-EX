using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace cYo.Projects.ComicRack.Downloader
{
	// Runs Girbons' comics-downloader (https://github.com/Girbons/comics-downloader, MIT) as a
	// separate program for the comic sites it reads (ComicExtra, ReadAllComics, ReadComicOnline)
	// and a few manga sites. It is downloaded from its GitHub releases when the user asks for it.
	public static class ComicsDownloaderTool
	{
		public const string ProjectUrl = "https://github.com/Girbons/comics-downloader";

		private const string LatestReleaseApi = "https://api.github.com/repos/Girbons/comics-downloader/releases/latest";

		private const string ExeName = "comics-downloader.exe";

		// The releases publish no checksums: the SHA-256 of releases checked for ComicRack
		private static readonly Dictionary<string, string> knownHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
		{
			["v0.33.9/comics-downloader-win-x86-64.exe"] = "93e1b482fb3ffc1df16f69617f4942bd66d8a06868a86b65601370bcb275b751",
			["v0.33.9/comics-downloader-win-386.exe"] = "d54b4364cecd8f9e2d4f1e1cd85ba05e6ea0dfe4f5005507f284be4e5d8280c7"
		};

		// Host names it reads (it matches them as parts of the host, like the program does)
		private static readonly string[] sites = { "comicextra", "readallcomics", "readcomiconline", "mangadex", "mangakakalot", "manganato", "mangatown", "mangareader.tv" };

		// The sites for the supported-sites list (main domain and name)
		public static readonly IReadOnlyList<SiteInfo> SupportedSites = new[]
		{
			new SiteInfo { Domain = "comicextra.net", Name = "ComicExtra" },
			new SiteInfo { Domain = "readallcomics.com", Name = "ReadAllComics" },
			new SiteInfo { Domain = "readcomiconline.li", Name = "ReadComicOnline" },
			new SiteInfo { Domain = "mangadex.org", Name = "MangaDex" },
			new SiteInfo { Domain = "mangakakalot.com", Name = "MangaKakalot" },
			new SiteInfo { Domain = "manganato.com", Name = "Manganato" },
			new SiteInfo { Domain = "mangatown.com", Name = "MangaTown" },
			new SiteInfo { Domain = "mangareader.tv", Name = "MangaReader" }
		};

		public static string ToolFolder { get; set; }

		public static string InstalledVersion
		{
			get
			{
				try
				{
					string file = ToolFolder == null ? null : Path.Combine(ToolFolder, "version.txt");
					return file != null && File.Exists(file) ? File.ReadAllText(file).Trim() : null;
				}
				catch (Exception)
				{
					return null;
				}
			}
		}

		public static string FindExecutable()
		{
			List<string> candidates = new List<string>();
			if (!string.IsNullOrEmpty(ToolFolder))
			{
				candidates.Add(Path.Combine(ToolFolder, ExeName));
			}
			foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
			{
				if (!string.IsNullOrWhiteSpace(dir))
				{
					try
					{
						candidates.Add(Path.Combine(dir.Trim().Trim('"'), ExeName));
					}
					catch (ArgumentException)
					{
					}
				}
			}
			return candidates.FirstOrDefault(File.Exists);
		}

		public static bool IsAvailable => FindExecutable() != null;

		public static bool Supports(string url)
		{
			string host = UrlUtility.Host(url ?? string.Empty).ToLowerInvariant();
			return host.Length > 0 && sites.Any(s => host.Contains(s));
		}

		#region Install

		public class UnverifiedReleaseException : Exception
		{
			public string Version { get; }

			public UnverifiedReleaseException(string version)
				: base($"comics-downloader {version} is newer than the releases ComicRack has checked, and the project publishes no checksums to verify it with.")
			{
				Version = version;
			}
		}

		// Downloads the latest Windows release into ToolFolder. A release whose checksum ComicRack
		// doesn't know is only installed with allowUnverified (UnverifiedReleaseException otherwise).
		public static async Task<string> InstallLatestAsync(bool allowUnverified, IProgress<string> progress, CancellationToken cancel)
		{
			if (string.IsNullOrEmpty(ToolFolder))
			{
				throw new InvalidOperationException("No tool folder set");
			}
			ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
			using (HttpClient http = new HttpClient())
			{
				http.DefaultRequestHeaders.UserAgent.ParseAdd("ComicRack-CE");
				http.Timeout = TimeSpan.FromMinutes(5);
				progress?.Report("Looking for the latest release");
				MangaDownloaderTool.GitHubRelease release = JsonConvert.DeserializeObject<MangaDownloaderTool.GitHubRelease>(await MangaDownloaderTool.GetString(http, LatestReleaseApi, cancel));
				string assetName = Environment.Is64BitOperatingSystem ? "comics-downloader-win-x86-64.exe" : "comics-downloader-win-386.exe";
				MangaDownloaderTool.GitHubAsset asset = release?.Assets?.FirstOrDefault(a => a.Name == assetName)
					?? throw new IOException($"The latest release ({release?.TagName ?? "?"}) has no {assetName}");
				knownHashes.TryGetValue(release.TagName + "/" + asset.Name, out string expected);
				if (expected == null && !allowUnverified)
				{
					throw new UnverifiedReleaseException(release.TagName);
				}

				progress?.Report($"Downloading {release.TagName} ({asset.Size / 1048576.0:0.0} MB)");
				byte[] data;
				using (HttpResponseMessage r = await http.GetAsync(asset.Url, cancel))
				{
					r.EnsureSuccessStatusCode();
					data = await r.Content.ReadAsByteArrayAsync();
				}
				if (expected != null)
				{
					string actual;
					using (SHA256 sha = SHA256.Create())
					{
						actual = string.Concat(sha.ComputeHash(data).Select(b => b.ToString("x2")));
					}
					if (actual != expected)
					{
						throw new IOException("The download doesn't match the checksum ComicRack knows for this release; nothing was installed");
					}
				}

				string staging = ToolFolder.TrimEnd('\\') + ".new";
				if (Directory.Exists(staging))
				{
					Directory.Delete(staging, true);
				}
				Directory.CreateDirectory(staging);
				File.WriteAllBytes(Path.Combine(staging, ExeName), data);
				File.WriteAllText(Path.Combine(staging, "version.txt"), release.TagName);
				if (Directory.Exists(ToolFolder))
				{
					Directory.Delete(ToolFolder, true);
				}
				Directory.CreateDirectory(Path.GetDirectoryName(ToolFolder.TrimEnd('\\')));
				Directory.Move(staging, ToolFolder);
				progress?.Report("Installed " + release.TagName);
				return release.TagName;
			}
		}

		public static async Task<string> LatestVersionAsync(CancellationToken cancel)
		{
			ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
			using (HttpClient http = new HttpClient())
			{
				http.DefaultRequestHeaders.UserAgent.ParseAdd("ComicRack-CE");
				http.Timeout = TimeSpan.FromSeconds(30);
				return JsonConvert.DeserializeObject<MangaDownloaderTool.GitHubRelease>(await MangaDownloaderTool.GetString(http, LatestReleaseApi, cancel))?.TagName;
			}
		}

		#endregion

		#region Running

		public static string FormatArgument(OutputFormat format)
		{
			return format == OutputFormat.Pdf ? "pdf" : "cbz";
		}

		// logrus lines: time="..." level=error msg="This site is not supported"
		private static readonly Regex logLine = new Regex(@"level=(?<level>\w+)\s+msg=(?:""(?<msg>(?:[^""\\]|\\.)*)""|(?<msg>\S+))");

		public class LogEntry
		{
			public string Level { get; set; }

			public string Message { get; set; }
		}

		public static LogEntry ParseLine(string line)
		{
			Match m = logLine.Match(line ?? string.Empty);
			if (!m.Success)
			{
				return null;
			}
			return new LogEntry { Level = m.Groups["level"].Value.ToLowerInvariant(), Message = Regex.Unescape(m.Groups["msg"].Value) };
		}

		// Downloads the comic (a series page gets every issue, as the program decides) into
		// stagingFolder (comics/<site>/<name>/<name>-<issue>.<format>). onSaved runs for each
		// finished file.
		public static MangaDownloaderTool.RunResult Download(string url, string stagingFolder, OutputFormat format, Action<string> onLine, Action<string> onSaved, CancellationToken cancel)
		{
			string exe = FindExecutable() ?? throw new MangaDownloaderTool.ToolException("comics-downloader isn't installed", null);
			Directory.CreateDirectory(stagingFolder);
			HashSet<string> reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			object sync = new object();
			void ReportNewFiles()
			{
				lock (sync)
				{
					foreach (string file in Directory.GetFiles(stagingFolder, "*.*", SearchOption.AllDirectories)
						.Where(f => new[] { ".cbz", ".cbr", ".pdf", ".epub" }.Contains(Path.GetExtension(f).ToLowerInvariant()))
						.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
					{
						if (reported.Add(file))
						{
							onSaved?.Invoke(file);
						}
					}
				}
			}
			string[] args = { "-url", url, "-format", FormatArgument(format), "-output", stagingFolder };
			MangaDownloaderTool.RunResult result = MangaDownloaderTool.RunProcess(exe, args, null, null, line =>
			{
				onLine?.Invoke(line);
				if (line.IndexOf("correctly saved", StringComparison.OrdinalIgnoreCase) >= 0)
				{
					ReportNewFiles();
				}
			}, cancel);
			ReportNewFiles();
			return result;
		}

		// The errors it logged (it exits with 0 even when nothing could be downloaded)
		public static List<string> Errors(MangaDownloaderTool.RunResult r)
		{
			return ((r.Output ?? string.Empty) + "\n" + (r.Errors ?? string.Empty)).Split('\n')
				.Select(ParseLine)
				.Where(e => e != null && (e.Level == "error" || e.Level == "fatal" || e.Level == "panic"))
				.Select(e => e.Message)
				.ToList();
		}

		#endregion
	}
}
