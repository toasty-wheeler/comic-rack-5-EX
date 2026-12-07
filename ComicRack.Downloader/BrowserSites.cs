using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace cYo.Projects.ComicRack.Downloader
{
	// Sites ComicRack can't read itself (they only answer web browsers) but the browser extension
	// can: the user opens the page in their browser, the extension sends it, and these read it.
	//
	//   GoComics   a strip page (gocomics.com/<comic>/yyyy/mm/dd): the strip, as "<Comic> yyyy-mm-dd"
	//   GetComics  a post (getcomics.org/<category>/<post>): the archives its download buttons lead to
	//              (GetComics' own server, Pixeldrain or MediaFire), which the browser downloads
	public static class BrowserSites
	{
		public const string GoComics = "GoComics";

		public const string GetComics = "GetComics";

		public const string NeedsBrowserMessage = "{0} only answers web browsers, so ComicRack can't download from it directly. " + DownloadJob.BrowserHint;

		public static string Find(string url)
		{
			string host = UrlUtility.Host(url ?? string.Empty).ToLowerInvariant();
			if (host == "gocomics.com" || host.EndsWith(".gocomics.com"))
			{
				return GoComics;
			}
			if (Regex.IsMatch(host, @"(^|\.)getcomics\.(org|info)$"))
			{
				return GetComics;
			}
			return null;
		}

		#region GoComics

		private static readonly Regex stripPath = new Regex(@"^/(?<comic>[^/]+)/(?<y>\d{4})/(?<m>\d{1,2})/(?<d>\d{1,2})/?$");

		// The strip image of a GoComics page, and the book's details; null when the page shows none
		public static string GoComicsStrip(string url, string html, GalleryInfo info)
		{
			HtmlDocument doc = Load(html);
			string strip = null;
			// The page's share image is the strip; its own <img> is the fallback
			string og = Meta(doc, "og:image");
			if (IsStripImage(og))
			{
				strip = og;
			}
			if (strip == null)
			{
				strip = doc.DocumentNode.SelectNodes("//img")?
					.Select(img => Absolute(url, FirstNonEmpty(img.GetAttributeValue("src", null), img.GetAttributeValue("data-src", null))))
					.FirstOrDefault(IsStripImage);
			}
			if (strip == null)
			{
				// Pages that build the strip with script carry its address in their data
				strip = Regex.Matches(html ?? string.Empty, @"https?:(?:\\?/){2}(?:featureassets\.gocomics\.com|assets\.amuniversal\.com)(?:\\?/[\w\-.%]+)+")
					.Cast<Match>().Select(x => x.Value.Replace("\\/", "/")).FirstOrDefault(IsStripImage);
			}
			if (strip == null)
			{
				return null;
			}

			Uri uri = new Uri(url);
			Match m = stripPath.Match(uri.AbsolutePath);
			string comic = Clean(Meta(doc, "og:title"));
			// "Garfield by Jim Davis for December 07, 2026 | GoComics.com" -> "Garfield", "Jim Davis"
			string author = null;
			Match by = Regex.Match(comic ?? string.Empty, @"^(?<name>.+?)\s+by\s+(?<author>.+?)(?:\s+for\s+.+)?(?:\s*\|.*)?$", RegexOptions.IgnoreCase);
			if (by.Success)
			{
				comic = by.Groups["name"].Value.Trim();
				author = by.Groups["author"].Value.Trim();
			}
			else if (comic != null)
			{
				comic = Regex.Replace(comic, @"\s*(\||-)\s*GoComics.*$", string.Empty, RegexOptions.IgnoreCase).Trim();
			}
			if (string.IsNullOrEmpty(comic) && m.Success)
			{
				comic = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(m.Groups["comic"].Value.Replace('-', ' '));
			}
			comic = FirstNonEmpty(comic, "GoComics");
			string date = null;
			if (m.Success && DateTime.TryParseExact($"{m.Groups["y"].Value}-{m.Groups["m"].Value.PadLeft(2, '0')}-{m.Groups["d"].Value.PadLeft(2, '0')}", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day))
			{
				date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
			}
			info.Fields["Series"] = comic;
			info.Fields["Title"] = date != null ? comic + " " + date : comic;
			info.Fields["Publisher"] = "GoComics";
			if (author != null)
			{
				info.Fields["Author"] = author;
			}
			if (date != null)
			{
				info.Fields["DateReleased"] = date;
			}
			return strip;
		}

		private static bool IsStripImage(string url)
		{
			if (!Uri.TryCreate(url ?? string.Empty, UriKind.Absolute, out Uri uri))
			{
				return false;
			}
			string host = uri.Host.ToLowerInvariant();
			// Strips are served from the comic assets hosts, not the site's own images (logos, avatars)
			return host.EndsWith("amuniversal.com") || host == "featureassets.gocomics.com" || (host.EndsWith("gocomics.com") && uri.AbsolutePath.Contains("/assets/"));
		}

		#endregion

		#region GetComics

		public class FileLink
		{
			public string Service;

			public string Url;
		}

		public class FileGroup
		{
			public string Title;

			public string Size;

			// Best first: GetComics' own server, then Pixeldrain and MediaFire
			public List<FileLink> Links = new List<FileLink>();
		}

		// Button text -> service; services the browser can't download directly are left out
		private static readonly (string Service, string[] Terms)[] services =
		{
			("GetComics", new[] { "download now", "main server", "main download", "main link", "mirror download", "mirror server", "mirror link", "link 1", "link 2", "getcomics" }),
			("Pixeldrain", new[] { "pixeldrain", "pixel drain" }),
			("MediaFire", new[] { "mediafire" })
		};

		private static readonly string[] unsupported = { "mega", "terabox", "wetransfer", "we transfer", "torrent", "magnet", "usersdrive", "userscloud", "zippyshare", "read online" };

		// The download groups of a GetComics post (one per issue or pack), and the post's details
		public static List<FileGroup> GetComicsFiles(string url, string html, GalleryInfo info, Action<string> log)
		{
			HtmlDocument doc = Load(html);
			HtmlNode body = doc.DocumentNode.SelectSingleNode("//section[contains(concat(' ', normalize-space(@class), ' '), ' post-contents ')]")
				?? doc.DocumentNode.SelectSingleNode("//article") ?? doc.DocumentNode;
			string title = Clean(doc.DocumentNode.SelectSingleNode("//h1")?.InnerText) ?? Clean(Meta(doc, "og:title"));
			if (!string.IsNullOrEmpty(title))
			{
				title = Regex.Replace(title, @"\s*[|–-]\s*GetComics.*$", string.Empty, RegexOptions.IgnoreCase).Trim();
				info.Fields["Title"] = title;
				Match year = Regex.Match(title, @"\((?<y>(19|20)\d{2})(?:\s*-\s*\d{2,4})?\)");
				if (year.Success)
				{
					info.Fields["DateReleased"] = year.Groups["y"].Value;
				}
				// "Batman #150 (2024)" -> "Batman"; packs keep their whole name
				string series = Regex.Replace(title, @"\s*(#\s*\d.*|\(\s*(19|20)\d{2}.*|\bVol(ume|\.)?\s*\d.*|\bTPB\b.*)$", string.Empty, RegexOptions.IgnoreCase).Trim(' ', '-', '–', ':');
				if (series.Length > 0 && series.Length < title.Length)
				{
					info.Fields["Series"] = series;
				}
			}
			info.Fields["Publisher"] = FirstNonEmpty(PublisherFromCategory(doc), info["Publisher"]);

			List<FileGroup> groups = new List<FileGroup>();
			HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			FileGroup current = null;
			int skipped = 0;
			// Walk the post in order: a "Language ... Year ... Size" paragraph starts a group, the
			// buttons after it (until the next rule) belong to it; list items carry their own links
			foreach (HtmlNode node in body.Descendants())
			{
				if (node.Name == "hr")
				{
					current = null;
					continue;
				}
				if (node.Name == "p" && !node.Descendants("p").Any() && node.InnerText.IndexOf("Language", StringComparison.OrdinalIgnoreCase) >= 0 && !node.Descendants("a").Any())
				{
					// "<strong>Batman #1</strong><br>Language : English | Year : 2024 | Size : 40 MB"
					string headerText = WebUtility.HtmlDecode(node.InnerText);
					current = new FileGroup
					{
						Title = Clean(headerText.Substring(0, headerText.IndexOf("Language", StringComparison.OrdinalIgnoreCase))) ?? title,
						Size = Clean(Regex.Match(headerText, @"Size\s*:\s*(?<s>[\d.,]+\s*[KMGT]B)", RegexOptions.IgnoreCase).Groups["s"].Value)
					};
					continue;
				}
				if (node.Name != "a")
				{
					continue;
				}
				string href = Absolute(url, node.GetAttributeValue("href", null));
				if (href == null || !seen.Add(href))
				{
					continue;
				}
				string text = (Clean(node.InnerText) + " " + node.GetAttributeValue("title", string.Empty)).ToLowerInvariant();
				string service = ServiceOf(text, href);
				if (service == null)
				{
					if (unsupported.Any(t => text.Contains(t)) || href.IndexOf("mega.nz", StringComparison.OrdinalIgnoreCase) >= 0)
					{
						skipped++;
					}
					continue;
				}
				bool button = node.Ancestors("div").Any(d => d.GetAttributeValue("class", string.Empty).IndexOf("aio-", StringComparison.OrdinalIgnoreCase) >= 0);
				HtmlNode item = node.Ancestors("li").FirstOrDefault();
				FileGroup group;
				if (button && current != null)
				{
					group = current;
				}
				else if (item != null)
				{
					// "Batman #1 (2024) : Main Server | Mega": the text before the first link
					string itemText = WebUtility.HtmlDecode(item.InnerText);
					string firstLink = WebUtility.HtmlDecode(item.Descendants("a").First().InnerText);
					int cut = firstLink.Length > 0 ? itemText.IndexOf(firstLink, StringComparison.Ordinal) : -1;
					string itemTitle = Clean(cut > 0 ? itemText.Substring(0, cut) : null)?.Trim(' ', ':', '|', '–', '-');
					itemTitle = string.IsNullOrEmpty(itemTitle) ? null : itemTitle;
					group = groups.FirstOrDefault(g => g.Title == itemTitle && itemTitle != null) ?? new FileGroup { Title = itemTitle ?? title };
				}
				else
				{
					group = current ?? new FileGroup { Title = title };
					current = group;
				}
				if (!groups.Contains(group))
				{
					groups.Add(group);
				}
				if (!group.Links.Any(l => l.Service == service))
				{
					group.Links.Add(new FileLink { Service = service, Url = href });
				}
			}
			foreach (FileGroup g in groups)
			{
				g.Links = g.Links.OrderBy(l => Array.FindIndex(services, s => s.Service == l.Service)).ToList();
			}
			if (skipped > 0)
			{
				log?.Invoke($"{skipped} link(s) to Mega, torrents or other hosts were skipped (the browser can't download them directly)");
			}
			// Cover-only groups aren't comics
			return groups.Where(g => g.Links.Count > 0 && !Regex.IsMatch(g.Title ?? string.Empty, @"(?i)^\s*covers?\b")).ToList();
		}

		private static string ServiceOf(string text, string href)
		{
			string h = href.ToLowerInvariant();
			if (h.Contains("pixeldrain.com"))
			{
				return "Pixeldrain";
			}
			if (h.Contains("mediafire.com"))
			{
				return "MediaFire";
			}
			if (unsupported.Any(t => text.Contains(t)))
			{
				return null;
			}
			foreach (var s in services)
			{
				if (s.Terms.Any(t => text.Contains(t)))
				{
					// GetComics' own buttons go through its /dls/ redirects
					return s.Service == "GetComics" && !Regex.IsMatch(h, @"getcomics\.(org|info)/|/dls?/|/dlds/|comicfiles") ? null : s.Service;
				}
			}
			return null;
		}

		private static string PublisherFromCategory(HtmlDocument doc)
		{
			// Posts link their category ("DC", "Marvel", "Image", ...) with rel="category tag"
			string cat = Clean(doc.DocumentNode.SelectSingleNode("//a[contains(@rel,'category')]")?.InnerText);
			return cat != null && !Regex.IsMatch(cat, @"(?i)^(other comics|manga|news|sponsored|weekly packs?)$") ? cat : null;
		}

		#endregion

		private static HtmlDocument Load(string html)
		{
			HtmlDocument doc = new HtmlDocument();
			doc.LoadHtml(html ?? string.Empty);
			return doc;
		}

		private static string Meta(HtmlDocument doc, string name)
		{
			HtmlNode n = doc.DocumentNode.SelectSingleNode($"//meta[@property='{name}' or @name='{name}']");
			return Clean(n?.GetAttributeValue("content", null));
		}

		private static string Absolute(string baseUrl, string href)
		{
			if (string.IsNullOrWhiteSpace(href))
			{
				return null;
			}
			href = WebUtility.HtmlDecode(href.Trim());
			return Uri.TryCreate(new Uri(baseUrl), href, out Uri u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) ? u.AbsoluteUri : null;
		}

		private static string Clean(string s)
		{
			if (s == null)
			{
				return null;
			}
			s = Regex.Replace(WebUtility.HtmlDecode(s), @"\s+", " ").Trim();
			return s.Length == 0 ? null : s;
		}

		private static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
	}
}
