using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Newtonsoft.Json;

namespace cYo.Projects.ComicRack.Downloader.Webcomics.Dosage
{
	// One webcomic as described by dosage (https://github.com/webcomics/dosage, MIT): where its
	// newest strip is, how to find the strip image(s) and the link to the previous strip
	public class DosageComic
	{
		// dosage's name, e.g. "XKCD" or "ComicFury/Foo"
		[JsonProperty("name")]
		public string Name { get; set; }

		// "xpath" (HTML parser) or "regex" (searched in the page source)
		[JsonProperty("kind")]
		public string Kind { get; set; }

		[JsonProperty("url")]
		public string Url { get; set; }

		[JsonProperty("first")]
		public string FirstStripUrl { get; set; }

		[JsonProperty("image")]
		public List<string> ImageSearch { get; set; }

		[JsonProperty("prev")]
		public List<string> PrevSearch { get; set; }

		[JsonProperty("multi")]
		public bool MultipleImagesPerStrip { get; set; }

		[JsonProperty("adult")]
		public bool Adult { get; set; }

		// The comic has ended (or moved): no new strips
		[JsonProperty("ended")]
		public bool Ended { get; set; }

		[JsonProperty("lang")]
		public string Language { get; set; }

		// The image search returns JSON; the image is this property of it (GoComics)
		[JsonProperty("imageJson")]
		public string ImageJson { get; set; }

		// null: the newest strip is at Url; "indirect": found on Url (or StartUrl) with LatestSearch;
		// "bounce": back to the previous strip and forward again with NextSearch
		[JsonProperty("start")]
		public string Start { get; set; }

		[JsonProperty("startUrl")]
		public string StartUrl { get; set; }

		[JsonProperty("latest")]
		public List<string> LatestSearch { get; set; }

		[JsonProperty("next")]
		public List<string> NextSearch { get; set; }

		[JsonIgnore]
		public bool IsXPath => Kind != "regex";

		// "Foo" for "ComicFury/Foo"
		[JsonIgnore]
		public string Title
		{
			get
			{
				int slash = Name.LastIndexOf('/');
				return SplitWords(slash < 0 ? Name : Name.Substring(slash + 1));
			}
		}

		// "ComicFury" for "ComicFury/Foo", else the site
		[JsonIgnore]
		public string Family
		{
			get
			{
				int slash = Name.LastIndexOf('/');
				return slash < 0 ? Regex.Replace(UrlUtility.Host(Url), @"^www\.", string.Empty, RegexOptions.IgnoreCase) : Name.Substring(0, slash);
			}
		}

		// dosage names are CamelCase ("TheOrderOfTheStick"): show them with spaces
		private static string SplitWords(string name)
		{
			string s = Regex.Replace(name, @"(?<=[a-z])(?=[A-Z0-9])|(?<=[0-9])(?=[A-Z][a-z])|(?<=[A-Z])(?=[A-Z][a-z])", " ");
			return s.Replace('_', ' ').Trim();
		}

		public override string ToString() => Name;
	}

	// The comics exported from dosage (DosageComics.json, see export_dosage.py)
	public static class DosageCatalog
	{
		private static readonly object sync = new object();

		private static List<DosageComic> comics;

		public static IReadOnlyList<DosageComic> Comics
		{
			get
			{
				lock (sync)
				{
					return comics ?? (comics = Load());
				}
			}
		}

		private static List<DosageComic> Load()
		{
			Assembly assembly = typeof(DosageCatalog).Assembly;
			using (Stream s = assembly.GetManifestResourceStream("DosageComics.json"))
			{
				if (s == null)
				{
					return new List<DosageComic>();
				}
				using (StreamReader reader = new StreamReader(s))
				{
					List<DosageComic> list = JsonConvert.DeserializeObject<List<DosageComic>>(reader.ReadToEnd()) ?? new List<DosageComic>();
					return list.Where(c => !string.IsNullOrEmpty(c.Name) && !string.IsNullOrEmpty(c.Url) && c.ImageSearch != null && c.ImageSearch.Count > 0).ToList();
				}
			}
		}

		public static DosageComic Find(string name)
		{
			return string.IsNullOrEmpty(name) ? null : Comics.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
		}

		// The comic whose address the page is on (the longest matching address wins)
		public static DosageComic FindByUrl(string url)
		{
			if (!Uri.TryCreate(url ?? string.Empty, UriKind.Absolute, out Uri uri))
			{
				return null;
			}
			string page = Key(uri);
			DosageComic best = null;
			int bestLength = -1;
			foreach (DosageComic c in Comics)
			{
				foreach (string candidate in new[] { c.Url, c.StartUrl })
				{
					if (candidate == null || !Uri.TryCreate(candidate, UriKind.Absolute, out Uri cu))
					{
						continue;
					}
					string key = Key(cu);
					// Same host, and the page is at or below the comic's address
					if ((page == key || page.StartsWith(key.EndsWith("/") ? key : key + "/", StringComparison.Ordinal)) && key.Length > bestLength)
					{
						best = c;
						bestLength = key.Length;
					}
				}
			}
			return best;
		}

		// host without "www." + path, lower case, without query and file names like index.php
		private static string Key(Uri uri)
		{
			string host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host.Substring(4) : uri.Host;
			string path = Regex.Replace(uri.AbsolutePath, @"/(index\.(php|html?|aspx?))?$", "/", RegexOptions.IgnoreCase);
			return (host + path).ToLowerInvariant().TrimEnd('/');
		}

		// Comics whose name or site contains every word
		public static List<DosageComic> Search(string text, bool includeAdult)
		{
			string[] words = (text ?? string.Empty).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
			return Comics.Where(c => includeAdult || !c.Adult)
				.Where(c => words.All(w => c.Name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0
					|| c.Title.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0
					|| c.Url.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0))
				.ToList();
		}
	}
}
