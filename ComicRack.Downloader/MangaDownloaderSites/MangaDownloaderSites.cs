using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace cYo.Projects.ComicRack.Downloader
{
	public class MangaDownloaderSite
	{
		[JsonProperty("domain")]
		public string Domain { get; set; }

		[JsonProperty("url")]
		public string Url { get; set; }

		[JsonProperty("notes")]
		public string Notes { get; set; }

		// Needs manga-downloader's browser mode, which ComicRack keeps off
		[JsonProperty("browser")]
		public bool Browser { get; set; }

		public bool Adult => Notes != null && Notes.IndexOf("NSFW", StringComparison.OrdinalIgnoreCase) >= 0;
	}

	// The sites manga-downloader's README lists (exported by export_manga_downloader_sites.py),
	// for the Supported Sites list
	public static class MangaDownloaderSites
	{
		private static readonly Lazy<IReadOnlyList<MangaDownloaderSite>> sites = new Lazy<IReadOnlyList<MangaDownloaderSite>>(Load);

		public static IReadOnlyList<MangaDownloaderSite> All => sites.Value;

		private static IReadOnlyList<MangaDownloaderSite> Load()
		{
			try
			{
				using (Stream s = typeof(MangaDownloaderSites).Assembly.GetManifestResourceStream("MangaDownloaderSites.json"))
				using (StreamReader r = new StreamReader(s))
				{
					return JsonConvert.DeserializeObject<List<MangaDownloaderSite>>(r.ReadToEnd()).Where(x => !string.IsNullOrEmpty(x.Domain)).ToList();
				}
			}
			catch (Exception)
			{
				return new MangaDownloaderSite[0];
			}
		}
	}
}
