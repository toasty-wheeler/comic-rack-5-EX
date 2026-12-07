using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace cYo.Projects.ComicRack.Downloader
{
	// Runs elboletaire's manga-downloader (https://github.com/elboletaire/manga-downloader, AGPL-3.0)
	// as a separate program for sites the HDoujin modules can't do. ComicRack does not include its
	// code: the program is downloaded from its GitHub releases when the user asks for it.
	//
	// Its browser mode (sites marked * in its list, which drives a browser through Cloudflare checks)
	// is kept off: MANGA_DOWNLOADER_BROWSER points at a file that doesn't exist, so those sites fail
	// with a message pointing to the ComicRack browser extension instead.
	public static class MangaDownloaderTool
	{
		public const string ProjectUrl = "https://github.com/elboletaire/manga-downloader";

		private const string LatestReleaseApi = "https://api.github.com/repos/elboletaire/manga-downloader/releases/latest";

		private const string ExeName = "manga-downloader.exe";

		// Chapter links made for a webcomic episode: <series url>#md-chapter=<number>
		public const string ChapterFragment = "#md-chapter=";

		// Where ComicRack installs it (set by the app)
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

		// ComicRack's copy, then a copy installed by the tool's own install script, then PATH
		public static string FindExecutable()
		{
			List<string> candidates = new List<string>();
			if (!string.IsNullOrEmpty(ToolFolder))
			{
				candidates.Add(Path.Combine(ToolFolder, ExeName));
			}
			candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "manga-downloader", ExeName));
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

		#region Install

		// Downloads the latest Windows release, checks it against the release's SHA256SUMS and
		// unpacks it into ToolFolder. Returns the installed version.
		public static async Task<string> InstallLatestAsync(IProgress<string> progress, CancellationToken cancel)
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
				string json = await GetString(http, LatestReleaseApi, cancel);
				GitHubRelease release = JsonConvert.DeserializeObject<GitHubRelease>(json);
				string arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "windows-arm64" : Environment.Is64BitOperatingSystem ? "windows-amd64" : "windows-32bit-legacy";
				GitHubAsset zip = release?.Assets?.FirstOrDefault(a => a.Name == $"manga-downloader-{release.TagName}-{arch}.zip");
				GitHubAsset sums = release?.Assets?.FirstOrDefault(a => a.Name == $"manga-downloader-{release.TagName}-SHA256SUMS.txt");
				if (zip == null || sums == null)
				{
					throw new IOException($"The latest release ({release?.TagName ?? "?"}) has no {arch} download");
				}
				string sumsText = await GetString(http, sums.Url, cancel);
				string expected = sumsText.Split('\n').Select(l => l.Trim().Split(new[] { ' ', '\t', '*' }, StringSplitOptions.RemoveEmptyEntries))
					.Where(p => p.Length == 2 && p[1] == zip.Name).Select(p => p[0].ToLowerInvariant()).FirstOrDefault();
				if (expected == null)
				{
					throw new IOException("The release's checksum list doesn't name " + zip.Name);
				}

				progress?.Report($"Downloading {release.TagName} ({zip.Size / 1048576.0:0.0} MB)");
				byte[] data;
				using (HttpResponseMessage r = await http.GetAsync(zip.Url, cancel))
				{
					r.EnsureSuccessStatusCode();
					data = await r.Content.ReadAsByteArrayAsync();
				}
				string actual;
				using (SHA256 sha = SHA256.Create())
				{
					actual = string.Concat(sha.ComputeHash(data).Select(b => b.ToString("x2")));
				}
				if (actual != expected)
				{
					throw new IOException("The download doesn't match the release's checksum; nothing was installed");
				}

				progress?.Report("Unpacking");
				string staging = ToolFolder.TrimEnd('\\') + ".new";
				if (Directory.Exists(staging))
				{
					Directory.Delete(staging, true);
				}
				Directory.CreateDirectory(staging);
				using (ZipArchive archive = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read))
				{
					string root = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
					foreach (ZipArchiveEntry entry in archive.Entries)
					{
						string target = Path.GetFullPath(Path.Combine(staging, entry.FullName));
						if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
						{
							continue;
						}
						if (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\"))
						{
							Directory.CreateDirectory(target);
							continue;
						}
						Directory.CreateDirectory(Path.GetDirectoryName(target));
						entry.ExtractToFile(target, true);
					}
				}
				// The exe may be in a sub folder of the archive
				string exe = Directory.GetFiles(staging, ExeName, SearchOption.AllDirectories).FirstOrDefault()
					?? throw new IOException("The release has no " + ExeName);
				string exeDir = Path.GetDirectoryName(exe);
				File.WriteAllText(Path.Combine(exeDir, "version.txt"), release.TagName);
				if (Directory.Exists(ToolFolder))
				{
					Directory.Delete(ToolFolder, true);
				}
				Directory.CreateDirectory(Path.GetDirectoryName(ToolFolder.TrimEnd('\\')));
				Directory.Move(exeDir, ToolFolder);
				if (Directory.Exists(staging))
				{
					Directory.Delete(staging, true);
				}
				progress?.Report("Installed " + release.TagName);
				return release.TagName;
			}
		}

		// The latest release's tag, to offer an update
		public static async Task<string> LatestVersionAsync(CancellationToken cancel)
		{
			ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
			using (HttpClient http = new HttpClient())
			{
				http.DefaultRequestHeaders.UserAgent.ParseAdd("ComicRack-CE");
				http.Timeout = TimeSpan.FromSeconds(30);
				return JsonConvert.DeserializeObject<GitHubRelease>(await GetString(http, LatestReleaseApi, cancel))?.TagName;
			}
		}

		internal static async Task<string> GetString(HttpClient http, string url, CancellationToken cancel)
		{
			using (HttpResponseMessage r = await http.GetAsync(url, cancel))
			{
				r.EnsureSuccessStatusCode();
				return await r.Content.ReadAsStringAsync();
			}
		}

		internal class GitHubRelease
		{
			[JsonProperty("tag_name")]
			public string TagName { get; set; }

			[JsonProperty("assets")]
			public List<GitHubAsset> Assets { get; set; }
		}

		internal class GitHubAsset
		{
			[JsonProperty("name")]
			public string Name { get; set; }

			[JsonProperty("browser_download_url")]
			public string Url { get; set; }

			[JsonProperty("size")]
			public long Size { get; set; }
		}

		#endregion

		#region Running

		public class Listing
		{
			[JsonProperty("title")]
			public string Title { get; set; }

			[JsonProperty("grabber")]
			public string Grabber { get; set; }

			[JsonProperty("chapters")]
			public List<ListedChapter> Chapters { get; set; } = new List<ListedChapter>();
		}

		public class ListedChapter
		{
			[JsonProperty("id")]
			public string Id { get; set; }

			[JsonProperty("number")]
			public double Number { get; set; }

			[JsonProperty("unnumbered")]
			public bool Unnumbered { get; set; }

			[JsonProperty("title")]
			public string Title { get; set; }

			[JsonProperty("language")]
			public string Language { get; set; }

			[JsonProperty("volume")]
			public int Volume { get; set; }

			[JsonProperty("locked")]
			public bool Locked { get; set; }

			public string NumberText => Number.ToString("0.###", CultureInfo.InvariantCulture);
		}

		// The site isn't one manga-downloader knows
		public class NotRecognizedException : Exception
		{
			public NotRecognizedException()
				: base("manga-downloader doesn't support this site")
			{
			}
		}

		public class ToolException : Exception
		{
			public string Details { get; }

			public ToolException(string message, string details)
				: base(message)
			{
				Details = details;
			}
		}

		public class RunResult
		{
			public int ExitCode { get; set; }

			public string Output { get; set; }

			public string Errors { get; set; }
		}

		private static readonly Regex ansi = new Regex(@"\x1b\[[0-9;?]*[A-Za-z]");

		public static string StripAnsi(string s) => s == null ? null : ansi.Replace(s, string.Empty);

		// Splits "<url>#md-chapter=12" into the series url and the chapter
		public static string SplitChapterLink(string url, out string chapter)
		{
			chapter = null;
			int i = url?.IndexOf(ChapterFragment, StringComparison.Ordinal) ?? -1;
			if (i < 0)
			{
				return url;
			}
			chapter = Uri.UnescapeDataString(url.Substring(i + ChapterFragment.Length));
			return url.Substring(0, i);
		}

		public static Listing List(string url, CancellationToken cancel)
		{
			RunResult r = Run(new[] { "list", "--json", url }, null, null, cancel);
			if (r.ExitCode != 0)
			{
				throw ErrorOf(r);
			}
			// The JSON is the last thing printed; notices may come before it
			string text = r.Output;
			int start = text.IndexOf('{');
			if (start < 0)
			{
				throw new ToolException("manga-downloader printed no chapter list", r.Output + r.Errors);
			}
			return JsonConvert.DeserializeObject<Listing>(text.Substring(start)) ?? new Listing();
		}

		// Runs the program; each output line goes to onLine. stdinText answers its questions.
		public static RunResult Run(IEnumerable<string> args, string stdinText, Action<string> onLine, CancellationToken cancel)
		{
			string exe = FindExecutable() ?? throw new ToolException("manga-downloader isn't installed", null);
			// No browser (see above), no colors
			Dictionary<string, string> environment = new Dictionary<string, string>
			{
				["MANGA_DOWNLOADER_BROWSER"] = Path.Combine(Path.GetTempPath(), "ComicRack-no-browser", "none.exe"),
				["NO_COLOR"] = "1"
			};
			return RunProcess(exe, args, environment, stdinText, onLine, cancel);
		}

		// Runs a command line program hidden; each output line (ANSI colors removed) goes to onLine
		internal static RunResult RunProcess(string exe, IEnumerable<string> args, IDictionary<string, string> environment, string stdinText, Action<string> onLine, CancellationToken cancel)
		{
			ProcessStartInfo psi = new ProcessStartInfo(exe, string.Join(" ", args.Select(Quote)))
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				StandardOutputEncoding = Encoding.UTF8,
				StandardErrorEncoding = Encoding.UTF8,
				WorkingDirectory = Path.GetTempPath()
			};
			foreach (KeyValuePair<string, string> v in environment ?? new Dictionary<string, string>())
			{
				psi.EnvironmentVariables[v.Key] = v.Value;
			}
			StringBuilder output = new StringBuilder();
			StringBuilder errors = new StringBuilder();
			using (Process p = new Process { StartInfo = psi })
			{
				p.OutputDataReceived += (s, e) =>
				{
					if (e.Data != null)
					{
						string line = StripAnsi(e.Data);
						lock (output)
						{
							output.AppendLine(line);
						}
						onLine?.Invoke(line);
					}
				};
				p.ErrorDataReceived += (s, e) =>
				{
					if (e.Data != null)
					{
						string line = StripAnsi(e.Data);
						lock (errors)
						{
							errors.AppendLine(line);
						}
						onLine?.Invoke(line);
					}
				};
				p.Start();
				p.BeginOutputReadLine();
				p.BeginErrorReadLine();
				try
				{
					if (stdinText != null)
					{
						p.StandardInput.Write(stdinText);
					}
					p.StandardInput.Close();
				}
				catch (IOException)
				{
				}
				using (cancel.Register(() =>
				{
					try
					{
						if (!p.HasExited)
						{
							p.Kill();
						}
					}
					catch (Exception)
					{
					}
				}))
				{
					p.WaitForExit();
				}
				cancel.ThrowIfCancellationRequested();
				lock (output)
				{
					lock (errors)
					{
						return new RunResult { ExitCode = p.ExitCode, Output = output.ToString(), Errors = errors.ToString() };
					}
				}
			}
		}

		// Turns a failed run into an error with a useful message
		public static Exception ErrorOf(RunResult r)
		{
			string all = (r.Output ?? string.Empty) + "\n" + (r.Errors ?? string.Empty);
			if (all.IndexOf("Site not recognised", StringComparison.OrdinalIgnoreCase) >= 0 || all.IndexOf("Site not recognized", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return new NotRecognizedException();
			}
			if (all.IndexOf("MANGA_DOWNLOADER_BROWSER", StringComparison.Ordinal) >= 0 || Regex.IsMatch(all, @"(?i)no (chromium|supported )?browser"))
			{
				return new ToolException("This site needs manga-downloader's browser mode (a Cloudflare check or JavaScript), which ComicRack doesn't use. " + DownloadJob.BrowserHint, all.Trim());
			}
			string message = all.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("- saved file")).LastOrDefault() ?? $"manga-downloader stopped with exit code {r.ExitCode}";
			return new ToolException("manga-downloader: " + message, all.Trim());
		}

		internal static string Quote(string arg)
		{
			if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0)
			{
				return arg;
			}
			// Windows argument quoting: backslashes before a quote are doubled
			StringBuilder sb = new StringBuilder("\"");
			int slashes = 0;
			foreach (char c in arg)
			{
				if (c == '\\')
				{
					slashes++;
					continue;
				}
				if (c == '"')
				{
					sb.Append('\\', slashes * 2 + 1);
				}
				else
				{
					sb.Append('\\', slashes);
				}
				slashes = 0;
				sb.Append(c);
			}
			sb.Append('\\', slashes * 2);
			return sb.Append('"').ToString();
		}

		#endregion
	}
}
