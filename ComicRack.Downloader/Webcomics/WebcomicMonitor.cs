using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using HtmlAgilityPack;
using Newtonsoft.Json;
using cYo.Projects.ComicRack.Downloader.Webcomics.Dosage;

namespace cYo.Projects.ComicRack.Downloader.Webcomics
{
	public enum WebcomicSource
	{
		// RSS or Atom feed
		Feed,
		// The chapter list of the site's download module
		Chapters,
		// The chapter list read by manga-downloader
		MangaDownloader,
		// Strip pages read with dosage's comic list (DosageName)
		Dosage
	}

	public class WebcomicEntry
	{
		public string Id { get; set; }

		public string Title { get; set; }

		public string Link { get; set; }

		public DateTime? Published { get; set; }

		public DateTime FoundAt { get; set; }

		public bool Seen { get; set; }
	}

	public class Webcomic
	{
		public string Id { get; set; } = Guid.NewGuid().ToString("N");

		public string Title { get; set; }

		public string PageUrl { get; set; }

		public string FeedUrl { get; set; }

		public WebcomicSource Source { get; set; }

		// The dosage comic (Source Dosage)
		public string DosageName { get; set; }

		public DateTime AddedAt { get; set; }

		public DateTime? CheckedAt { get; set; }

		public string LastError { get; set; }

		// Sends new episodes to the Downloads tab (when a site module supports them)
		public bool AutoDownload { get; set; }

		// The web comic file (.cbw) its downloaded and read pages are saved in
		public string ArchivePath { get; set; }

		// Newest first
		public List<WebcomicEntry> Entries { get; set; } = new List<WebcomicEntry>();

		[JsonIgnore]
		public int UnseenCount => Entries.Count(e => !e.Seen);

		[JsonIgnore]
		public WebcomicEntry Latest => Entries.FirstOrDefault();
	}

	public class WebcomicException : Exception
	{
		public WebcomicException(string message)
			: base(message)
		{
		}
	}

	public class NewEntriesEventArgs : EventArgs
	{
		public Webcomic Webcomic { get; }

		public IReadOnlyList<WebcomicEntry> Entries { get; }

		public NewEntriesEventArgs(Webcomic webcomic, IReadOnlyList<WebcomicEntry> entries)
		{
			Webcomic = webcomic;
			Entries = entries;
		}
	}

	// Keeps the list of followed webcomics and checks them for new episodes in the background
	public partial class WebcomicMonitor : IDisposable
	{
		private const int MaxEntries = 5000;

		private readonly string storeFile;

		private readonly Func<ModuleCatalog> catalog;

		private readonly List<Webcomic> webcomics = new List<Webcomic>();

		private readonly CancellationTokenSource disposed = new CancellationTokenSource();

		private Timer timer;

		private int checking;

		private int intervalMinutes = 60;

		// Guards the list and every Webcomic/WebcomicEntry in it; hold it while reading them
		public object Sync { get; } = new object();

		public int IntervalMinutes
		{
			get => intervalMinutes;
			set => intervalMinutes = Math.Max(10, value);
		}

		public bool IsChecking => checking != 0;

		// The list or a webcomic in it changed (raised on a background thread)
		public event EventHandler Changed;

		// A check found new episodes (raised on a background thread)
		public event EventHandler<NewEntriesEventArgs> NewEntries;

		public WebcomicMonitor(string storeFile, Func<ModuleCatalog> catalog)
		{
			this.storeFile = storeFile;
			this.catalog = catalog;
			Load();
		}

		public List<Webcomic> Webcomics
		{
			get
			{
				lock (Sync)
				{
					return webcomics.ToList();
				}
			}
		}

		public int UnseenCount
		{
			get
			{
				lock (Sync)
				{
					return webcomics.Sum(w => w.UnseenCount);
				}
			}
		}

		// Checks webcomics that are due once a minute; the first check runs shortly after startup
		public void Start()
		{
			if (timer == null)
			{
				timer = new Timer(_ => CheckDue(), null, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1));
			}
		}

		#region List

		// Finds the feed (or site module) for a page, reads the current episodes and adds the
		// webcomic; the episodes already out count as seen. Blocks; throws WebcomicException.
		public Webcomic Add(string url, CancellationToken cancel)
		{
			url = (url ?? string.Empty).Trim();
			if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
			{
				throw new WebcomicException("Please enter the link (URL) of a webcomic page or of its RSS feed.");
			}
			return AddNew(Discover(url, cancel));
		}

		// Follows a comic from dosage's list (reads its newest strips; they count as seen)
		public Webcomic AddDosage(DosageComic comic, CancellationToken cancel)
		{
			return AddNew(NewFromDosage(comic, cancel));
		}

		private Webcomic AddNew(Webcomic webcomic)
		{
			lock (Sync)
			{
				Webcomic existing = webcomics.FirstOrDefault(w => SameUrl(w.PageUrl, webcomic.PageUrl) || (w.FeedUrl != null && SameUrl(w.FeedUrl, webcomic.FeedUrl))
					|| (w.DosageName != null && string.Equals(w.DosageName, webcomic.DosageName, StringComparison.OrdinalIgnoreCase)));
				if (existing != null)
				{
					throw new WebcomicException($"\"{existing.Title}\" is already in the list.");
				}
				webcomic.AddedAt = DateTime.UtcNow;
				webcomics.Add(webcomic);
				Save();
			}
			OnChanged();
			try
			{
				EnsureArchive(webcomic, network: true);
			}
			catch (Exception)
			{
				// Made later (when its first episode is downloaded, or at the next start)
			}
			return webcomic;
		}

		public void Remove(Webcomic webcomic)
		{
			lock (Sync)
			{
				webcomics.Remove(webcomic);
				Save();
			}
			OnChanged();
		}

		public void Update(Action change)
		{
			lock (Sync)
			{
				change();
				Save();
			}
			OnChanged();
		}

		public void MarkSeen(Webcomic webcomic, IEnumerable<WebcomicEntry> entries = null)
		{
			Update(() =>
			{
				foreach (WebcomicEntry e in entries ?? webcomic.Entries)
				{
					e.Seen = true;
				}
			});
		}

		#endregion

		#region Checking

		private void CheckDue()
		{
			EnsureArchives();
			List<Webcomic> due;
			lock (Sync)
			{
				DateTime now = DateTime.UtcNow;
				due = webcomics.Where(w => w.CheckedAt == null || now - w.CheckedAt.Value >= TimeSpan.FromMinutes(IntervalMinutes)).ToList();
			}
			Check(due);
		}

		// Checks now, on the calling thread
		public void CheckAll()
		{
			Check(Webcomics);
		}

		public void Check(IEnumerable<Webcomic> list)
		{
			if (Interlocked.Exchange(ref checking, 1) != 0)
			{
				return;
			}
			try
			{
				OnChanged();
				foreach (Webcomic webcomic in list)
				{
					if (disposed.IsCancellationRequested)
					{
						break;
					}
					CheckOne(webcomic);
				}
			}
			finally
			{
				checking = 0;
				OnChanged();
			}
		}

		private void CheckOne(Webcomic webcomic)
		{
			List<WebcomicEntry> fetched;
			string error = null;
			try
			{
				fetched = Fetch(webcomic, disposed.Token);
			}
			catch (Exception e) when (!(e is OperationCanceledException))
			{
				fetched = null;
				error = e is WebcomicException || e is ModuleException ? e.Message : e.GetType().Name + ": " + e.Message;
			}
			catch (OperationCanceledException)
			{
				return;
			}
			List<WebcomicEntry> added = new List<WebcomicEntry>();
			lock (Sync)
			{
				if (!webcomics.Contains(webcomic))
				{
					return;
				}
				webcomic.CheckedAt = DateTime.UtcNow;
				webcomic.LastError = error;
				if (fetched != null)
				{
					added = Merge(webcomic, fetched);
				}
				Save();
			}
			OnChanged();
			if (added.Count > 0)
			{
				NewEntries?.Invoke(this, new NewEntriesEventArgs(webcomic, added));
			}
		}

		// Adds episodes not seen before (at the top, newest first); returns the new ones
		private static List<WebcomicEntry> Merge(Webcomic webcomic, List<WebcomicEntry> fetched)
		{
			Dictionary<string, WebcomicEntry> known = webcomic.Entries.GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First());
			// Known episodes keep their state; a better link replaces the old one (a dosage strip
			// first seen on the comic's front page is later found at its own address)
			foreach (WebcomicEntry e in fetched)
			{
				if (known.TryGetValue(e.Id, out WebcomicEntry old) && !string.IsNullOrEmpty(e.Link) && old.Link != e.Link && webcomic.Source == WebcomicSource.Dosage)
				{
					old.Link = e.Link;
					old.Title = e.Title;
				}
			}
			List<WebcomicEntry> added = fetched.Where(e => !known.ContainsKey(e.Id)).ToList();
			if (added.Count == 0)
			{
				return added;
			}
			// A feed that suddenly has nothing but unknown entries changed its IDs (site redesign):
			// take the new list without announcing every old episode as new
			bool silently = webcomic.Entries.Count > 0 && added.Count == fetched.Count && fetched.Count > 5;
			DateTime now = DateTime.UtcNow;
			foreach (WebcomicEntry e in added)
			{
				e.FoundAt = now;
				e.Seen = silently;
			}
			webcomic.Entries.InsertRange(0, added);
			if (webcomic.Entries.Count > MaxEntries)
			{
				webcomic.Entries.RemoveRange(MaxEntries, webcomic.Entries.Count - MaxEntries);
			}
			return silently ? new List<WebcomicEntry>() : added;
		}

		private List<WebcomicEntry> Fetch(Webcomic webcomic, CancellationToken cancel)
		{
			if (webcomic.Source == WebcomicSource.Feed)
			{
				HttpSession session = new HttpSession();
				HttpResult r = session.Request("GET", webcomic.FeedUrl, null, null, null, null, true, cancel);
				ThrowIfFailed(r, webcomic.FeedUrl);
				if (!FeedReader.LooksLikeFeed(r.Text))
				{
					throw new WebcomicException("The feed address no longer returns a feed");
				}
				return FromFeed(FeedReader.Parse(r.Text, r.Url));
			}
			if (webcomic.Source == WebcomicSource.Dosage)
			{
				DosageComic comic = DosageCatalog.Find(webcomic.DosageName) ?? throw new WebcomicException("This webcomic is no longer in ComicRack's dosage comic list");
				HashSet<string> known;
				lock (Sync)
				{
					known = new HashSet<string>(webcomic.Entries.Select(e => e.Id));
				}
				return FromDosage(comic, known, cancel);
			}
			if (webcomic.Source == WebcomicSource.MangaDownloader)
			{
				return FromListing(ListWithTool(webcomic.PageUrl, cancel) ?? throw new WebcomicException("manga-downloader no longer supports this site"), webcomic.PageUrl);
			}
			SiteInfo site = catalog().FindSite(webcomic.PageUrl) ?? throw new WebcomicException("No download module supports this site any more");
			return FromChapters(SeriesReader.Read(catalog(), site, webcomic.PageUrl, cancel).Chapters);
		}

		// Null when manga-downloader isn't installed or doesn't know the site
		private static MangaDownloaderTool.Listing ListWithTool(string url, CancellationToken cancel)
		{
			if (!MangaDownloaderTool.IsAvailable)
			{
				return null;
			}
			try
			{
				return MangaDownloaderTool.List(url, cancel);
			}
			catch (MangaDownloaderTool.NotRecognizedException)
			{
				return null;
			}
			catch (MangaDownloaderTool.ToolException e)
			{
				throw new WebcomicException(e.Message);
			}
		}

		// Newest first; each episode links to the series page plus its chapter number
		private static List<WebcomicEntry> FromListing(MangaDownloaderTool.Listing listing, string pageUrl)
		{
			return listing.Chapters.Where(c => !c.Locked).OrderByDescending(c => c.Number).Select(c => new WebcomicEntry
			{
				Id = "md:" + (string.IsNullOrEmpty(c.Id) ? c.NumberText : c.Id),
				Title = string.IsNullOrWhiteSpace(c.Title) ? "Chapter " + c.NumberText : c.Title,
				Link = pageUrl + MangaDownloaderTool.ChapterFragment + c.NumberText
			}).GroupBy(e => e.Id).Select(g => g.First()).ToList();
		}

		private Webcomic NewFromTool(MangaDownloaderTool.Listing listing, string url, string pageTitle)
		{
			if (listing.Chapters.Count == 0)
			{
				throw new WebcomicException("manga-downloader found no chapters on this page. Use the page that lists all chapters of the comic.");
			}
			return new Webcomic
			{
				Title = FirstNonEmpty(listing.Title, pageTitle, url),
				PageUrl = url,
				Source = WebcomicSource.MangaDownloader,
				Entries = Seen(FromListing(listing, url)),
				CheckedAt = DateTime.UtcNow
			};
		}

		// Strip pages read when a dosage comic is added, and at most per check
		private const int DosageFirstRead = 10;

		private const int DosageCheckPages = 30;

		// Newest first, back to the first strip already known
		private static List<WebcomicEntry> FromDosage(DosageComic comic, HashSet<string> known, CancellationToken cancel)
		{
			List<WebcomicEntry> list = new List<WebcomicEntry>();
			List<DosageStrip> strips = new List<DosageStrip>();
			foreach (DosageStrip strip in new DosageScraper(comic).Walk(null, known.Count == 0 ? DosageFirstRead : DosageCheckPages, cancel))
			{
				WebcomicEntry entry = new WebcomicEntry
				{
					// Strip pages can change (the front page shows the newest strip); images don't
					Id = "dosage:" + System.Text.RegularExpressions.Regex.Replace(strip.Images[0], @"^https?://", string.Empty),
					Title = DosageScraper.ShortTitle(comic, strip),
					Link = DosageLinks.StripLink(comic, strip.PageUrl)
				};
				if (list.Any(e => e.Id == entry.Id))
				{
					break;
				}
				list.Add(entry);
				strips.Add(strip);
				if (known.Contains(entry.Id))
				{
					break;
				}
			}
			// Sites that give every strip the same page title: number them instead
			foreach (IGrouping<string, int> same in Enumerable.Range(0, list.Count).GroupBy(i => list[i].Title).Where(g => g.Count() > 1))
			{
				foreach (int i in same)
				{
					list[i].Title = DosageScraper.StripLabel(strips[i]);
				}
			}
			return list;
		}

		private static Webcomic NewFromDosage(DosageComic comic, CancellationToken cancel)
		{
			List<WebcomicEntry> entries = FromDosage(comic, new HashSet<string>(), cancel);
			if (entries.Count == 0)
			{
				throw new WebcomicException($"No strips of {comic.Title} were found. The site may have changed since ComicRack's copy of the dosage comic list was made.");
			}
			return new Webcomic
			{
				Title = comic.Title,
				PageUrl = comic.Url,
				Source = WebcomicSource.Dosage,
				DosageName = comic.Name,
				Entries = Seen(entries),
				CheckedAt = DateTime.UtcNow
			};
		}

		private static List<WebcomicEntry> FromFeed(Feed feed)
		{
			List<WebcomicEntry> entries = feed.Items.Select(i => new WebcomicEntry
			{
				Id = i.Id,
				Title = i.Title,
				Link = i.Link,
				Published = i.Published
			}).ToList();
			if (entries.All(e => e.Published != null))
			{
				entries = entries.OrderByDescending(e => e.Published).ToList();
			}
			return entries;
		}

		// Module chapter lists are oldest first
		private static List<WebcomicEntry> FromChapters(IEnumerable<ChapterEntry> chapters)
		{
			return chapters.Reverse().Select(c => new WebcomicEntry
			{
				Id = c.Url,
				Title = c.Title,
				Link = c.Url
			}).GroupBy(e => e.Id).Select(g => g.First()).ToList();
		}

		#endregion

		#region Discovery

		private Webcomic Discover(string url, CancellationToken cancel)
		{
			// A comic in dosage's list (and no site module): its strips can be downloaded, which a feed's can't
			if (catalog().FindSite(url) == null && DosageCatalog.FindByUrl(url) is DosageComic dosage)
			{
				try
				{
					return NewFromDosage(dosage, cancel);
				}
				catch (WebcomicException)
				{
					// The site changed: try its feed
				}
			}
			HttpSession session = new HttpSession();
			HttpResult page = session.Request("GET", url, null, null, null, null, true, cancel);
			if (!page.IsSuccess && catalog().FindSite(url) == null && ListWithTool(url, cancel) is MangaDownloaderTool.Listing direct)
			{
				return NewFromTool(direct, url, null);
			}
			ThrowIfFailed(page, url);

			if (FeedReader.LooksLikeFeed(page.Text))
			{
				Feed feed = FeedReader.Parse(page.Text, page.Url);
				return NewFromFeed(feed, page.Url, feed.Link ?? url, null);
			}

			HtmlDocument html = new HtmlDocument();
			html.LoadHtml(page.Text);
			string pageTitle = System.Net.WebUtility.HtmlDecode(html.DocumentNode.SelectSingleNode("//title")?.InnerText ?? string.Empty).Trim();
			SiteInfo site = catalog().FindSite(page.Url) ?? catalog().FindSite(url);

			// A feed of this comic (not the whole site) if the page links one; any feed for sites without a module
			Feed best = null;
			string bestUrl = null;
			foreach ((string candidate, bool fromPage) in FeedCandidates(html, page.Url))
			{
				cancel.ThrowIfCancellationRequested();
				Feed feed;
				string feedUrl;
				try
				{
					HttpResult r = session.Request("GET", candidate, null, null, null, page.Url, true, cancel);
					if (!r.IsSuccess || !FeedReader.LooksLikeFeed(r.Text))
					{
						continue;
					}
					feed = FeedReader.Parse(r.Text, r.Url);
					feedUrl = r.Url;
				}
				catch (Exception e) when (!(e is OperationCanceledException))
				{
					continue;
				}
				if (feed.Items.Count == 0)
				{
					continue;
				}
				bool specific = IsFeedOf(feed, page.Url) || IsSiteRoot(page.Url);
				if (specific)
				{
					return NewFromFeed(feed, feedUrl, page.Url, pageTitle);
				}
				// Sites with a module only use a feed the page itself links to
				if (best == null && (fromPage || site == null))
				{
					best = feed;
					bestUrl = feedUrl;
				}
			}

			if (site != null)
			{
				SeriesReader.Result series;
				try
				{
					series = SeriesReader.Read(catalog(), site, page.Url, cancel);
				}
				catch (Exception e) when (best == null && !(e is OperationCanceledException))
				{
					throw new WebcomicException($"The {site.Name} module could not read the episode list: {FirstLine(e.Message)}");
				}
				catch (Exception e) when (!(e is OperationCanceledException))
				{
					series = null;
				}
				if (series != null && series.Chapters.Count > 0)
				{
					return new Webcomic
					{
						Title = FirstNonEmpty(series.Info["Title"], pageTitle, page.Url),
						PageUrl = page.Url,
						Source = WebcomicSource.Chapters,
						Entries = Seen(FromChapters(series.Chapters)),
						CheckedAt = DateTime.UtcNow
					};
				}
				if (best == null)
				{
					throw new WebcomicException("This page has no episode list to follow. Use the page that lists all episodes (chapters) of the comic.");
				}
			}
			if (best != null)
			{
				return NewFromFeed(best, bestUrl, page.Url, pageTitle);
			}
			if (ListWithTool(page.Url, cancel) is MangaDownloaderTool.Listing listing)
			{
				return NewFromTool(listing, page.Url, pageTitle);
			}
			throw new WebcomicException("No RSS or Atom feed was found on this page, and no download module supports this site. If the comic has a feed, paste the feed's link instead.");
		}

		private static Webcomic NewFromFeed(Feed feed, string feedUrl, string pageUrl, string pageTitle)
		{
			// Feed titles like "QC RSS v2" or "Site - Feed" are worse than the page's title
			string feedTitle = feed.Title;
			if (feedTitle != null && System.Text.RegularExpressions.Regex.IsMatch(feedTitle, @"(?i)\b(rss|atom|feed)\b") && !string.IsNullOrWhiteSpace(pageTitle))
			{
				feedTitle = null;
			}
			return new Webcomic
			{
				Title = FirstNonEmpty(feedTitle, pageTitle, pageUrl),
				PageUrl = pageUrl,
				FeedUrl = feedUrl,
				Source = WebcomicSource.Feed,
				Entries = Seen(FromFeed(feed)),
				CheckedAt = DateTime.UtcNow
			};
		}

		private static List<WebcomicEntry> Seen(List<WebcomicEntry> entries)
		{
			DateTime now = DateTime.UtcNow;
			foreach (WebcomicEntry e in entries)
			{
				e.Seen = true;
				e.FoundAt = now;
			}
			return entries;
		}

		// Feeds the page links to (in order), then common feed locations
		private static IEnumerable<(string Url, bool FromPage)> FeedCandidates(HtmlDocument html, string pageUrl)
		{
			HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			List<(string, bool)> list = new List<(string, bool)>();
			void Add(string href, bool fromPage)
			{
				if (string.IsNullOrWhiteSpace(href))
				{
					return;
				}
				string abs = UrlUtility.Resolve(System.Net.WebUtility.HtmlDecode(href.Trim()), pageUrl);
				if (abs.StartsWith("http", StringComparison.OrdinalIgnoreCase) && seen.Add(abs))
				{
					list.Add((abs, fromPage));
				}
			}

			// <link rel="alternate" type="application/rss+xml">; comment feeds last
			IEnumerable<HtmlNode> alternates = (html.DocumentNode.SelectNodes("//link[@href]") ?? Enumerable.Empty<HtmlNode>())
				.Where(n => n.GetAttributeValue("rel", string.Empty).IndexOf("alternate", StringComparison.OrdinalIgnoreCase) >= 0)
				.Where(n =>
				{
					string type = n.GetAttributeValue("type", string.Empty);
					return type.IndexOf("rss", StringComparison.OrdinalIgnoreCase) >= 0 || type.IndexOf("atom", StringComparison.OrdinalIgnoreCase) >= 0;
				})
				.OrderBy(n => n.GetAttributeValue("title", string.Empty).IndexOf("comment", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0);
			foreach (HtmlNode n in alternates)
			{
				Add(n.GetAttributeValue("href", null), true);
			}

			// RSS buttons (e.g. webtoons.com)
			foreach (HtmlNode a in html.DocumentNode.SelectNodes("//a[@href]") ?? Enumerable.Empty<HtmlNode>())
			{
				string href = a.GetAttributeValue("href", string.Empty);
				string label = a.GetAttributeValue("class", string.Empty) + " " + a.GetAttributeValue("title", string.Empty) + " " + a.InnerText;
				bool rssLink = System.Text.RegularExpressions.Regex.IsMatch(href, @"(?i)([/?.]rss\b|/feed/?$|atom\.xml|/rss[/?]|rss\.xml|/feed\.xml)");
				if (rssLink && (label.IndexOf("rss", StringComparison.OrdinalIgnoreCase) >= 0 || label.IndexOf("feed", StringComparison.OrdinalIgnoreCase) >= 0 || href.IndexOf("rss", StringComparison.OrdinalIgnoreCase) >= 0))
				{
					Add(href, true);
				}
			}

			// Common places (WordPress comic themes and static site generators)
			Uri uri = new Uri(pageUrl);
			string root = uri.GetLeftPart(UriPartial.Authority);
			if (uri.AbsolutePath.Length > 1)
			{
				Add(pageUrl.Split('?', '#')[0].TrimEnd('/') + "/feed/", false);
			}
			foreach (string path in new[] { "/feed/", "/rss", "/rss.xml", "/atom.xml", "/feed.xml", "/comic/rss" })
			{
				Add(root + path, false);
			}
			return list.Take(12);
		}

		// The feed is about this page (its channel link is the page), not the whole site
		private static bool IsFeedOf(Feed feed, string pageUrl)
		{
			if (string.IsNullOrEmpty(feed.Link))
			{
				return false;
			}
			return SameUrl(feed.Link, pageUrl);
		}

		private static bool IsSiteRoot(string url)
		{
			return Uri.TryCreate(url, UriKind.Absolute, out Uri uri) && uri.AbsolutePath.Trim('/').Length == 0;
		}

		private static string NormalizeUrl(string url)
		{
			if (!Uri.TryCreate(url ?? string.Empty, UriKind.Absolute, out Uri uri))
			{
				return (url ?? string.Empty).Trim().ToLowerInvariant();
			}
			string host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host.Substring(4) : uri.Host;
			string query = string.Join("&", uri.Query.TrimStart('?').Split('&')
				.Where(p => p.Length > 0 && !p.StartsWith("page=", StringComparison.OrdinalIgnoreCase))
				.OrderBy(p => p, StringComparer.Ordinal));
			return (host + uri.AbsolutePath.TrimEnd('/') + (query.Length > 0 ? "?" + query : string.Empty)).ToLowerInvariant();
		}

		private static bool SameUrl(string a, string b)
		{
			return a != null && b != null && NormalizeUrl(a) == NormalizeUrl(b);
		}

		private static void ThrowIfFailed(HttpResult r, string url)
		{
			if (r.IsSuccess)
			{
				return;
			}
			if (ModuleScript.IsBotChallenge(r))
			{
				throw new WebcomicException($"{UrlUtility.Host(url)} answered with a Cloudflare bot check, which ComicRack can't pass.");
			}
			throw new WebcomicException($"HTTP {r.StatusCode} {r.StatusDescription} ({url})");
		}

		private static string FirstNonEmpty(params string[] values)
		{
			return values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
		}

		private static string FirstLine(string s)
		{
			int i = (s ?? string.Empty).IndexOfAny(new[] { '\r', '\n' });
			return i < 0 ? s : s.Substring(0, i);
		}

		#endregion

		#region Storage

		private class Store
		{
			public List<Webcomic> Webcomics { get; set; } = new List<Webcomic>();

			public Dictionary<string, string> Archives { get; set; } = new Dictionary<string, string>();
		}

		private void Load()
		{
			try
			{
				if (File.Exists(storeFile))
				{
					Store store = JsonConvert.DeserializeObject<Store>(File.ReadAllText(storeFile));
					webcomics.AddRange(store?.Webcomics?.Where(w => w != null) ?? Enumerable.Empty<Webcomic>());
					foreach (KeyValuePair<string, string> a in store?.Archives ?? new Dictionary<string, string>())
					{
						archives[a.Key] = a.Value;
					}
				}
			}
			catch (Exception)
			{
				// A damaged file is kept aside instead of being overwritten
				try
				{
					File.Copy(storeFile, storeFile + ".bad", overwrite: true);
				}
				catch (Exception)
				{
				}
			}
		}

		// Called with Sync held
		private void Save()
		{
			try
			{
				Directory.CreateDirectory(Path.GetDirectoryName(storeFile));
				string temp = storeFile + ".tmp";
				File.WriteAllText(temp, JsonConvert.SerializeObject(new Store { Webcomics = webcomics, Archives = archives }, Formatting.Indented));
				if (File.Exists(storeFile))
				{
					File.Replace(temp, storeFile, null);
				}
				else
				{
					File.Move(temp, storeFile);
				}
			}
			catch (Exception)
			{
			}
		}

		#endregion

		private void OnChanged()
		{
			Changed?.Invoke(this, EventArgs.Empty);
		}

		public void Dispose()
		{
			disposed.Cancel();
			timer?.Dispose();
		}
	}
}
