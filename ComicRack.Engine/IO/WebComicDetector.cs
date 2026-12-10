using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using cYo.Common.Net;
using cYo.Projects.ComicRack.Engine.IO.Cache;

namespace cYo.Projects.ComicRack.Engine.IO
{
	// Works out a web comic (.cbw) recipe from one comic page, or from an RSS/Atom feed of one:
	// which <img> is the strip, which link goes to the next strip, and where the comic starts.
	// The patterns are checked on two pages, so a pattern that only fits by chance is not used.
	public class WebComicDetector
	{
		public enum RecipeMode
		{
			// Start at the first page and follow the "next" links (the whole archive)
			FollowNextLinks,
			// Read the strip pages listed in an RSS/Atom feed (only what the feed still lists)
			FeedItems
		}

		public class Recipe
		{
			public RecipeMode Mode { get; set; }

			public string Name { get; set; }

			// Follow mode: the first comic page. Feed mode: the feed URL.
			public string StartUrl { get; set; }

			// The regex for the strip image on a comic page (group "link" is the URL)
			public string ImagePattern { get; set; }

			public int ImageMaximumMatches { get; set; } = int.MaxValue;

			// Follow mode: the regex for the next link. Feed mode: the regex for an item's page link.
			public string LinkPattern { get; set; }

			// The page the user gave (or a page from the feed), shown as the comic's web site
			public string WebSite { get; set; }

			public List<string> Notes { get; } = new List<string>();

			public WebComic ToWebComic()
			{
				WebComic.PageLink link = new WebComic.PageLink
				{
					Url = StartUrl,
					Type = Mode == RecipeMode.FeedItems ? WebComic.PageLinkType.IndexScraper : WebComic.PageLinkType.BrowseScraper
				};
				if (Mode == RecipeMode.FeedItems)
				{
					// Feeds list the newest first: read them oldest first, like a comic
					link.Parts.Add(new WebComic.PagePart { Pattern = LinkPattern, Reverse = true });
					link.Parts.Add(ImagePart());
				}
				else
				{
					link.Parts.Add(ImagePart());
					link.Parts.Add(new WebComic.PagePart { Pattern = LinkPattern });
				}
				WebComic comic = new WebComic
				{
					Info = new ComicInfo
					{
						Series = Name,
						Web = WebSite
					}
				};
				comic.Images.Add(link);
				return comic;
			}

			// The first few image URLs the recipe finds, with ComicRack's own scraper
			public IEnumerable<string> Preview(int count)
			{
				WebComic.PagePart start = new WebComic.PagePart { Pattern = StartUrl };
				IEnumerable<WebComic.PageLink> pages = Mode == RecipeMode.FeedItems
					? WebComic.GetIndexScraperPages(refresh: true, start, new WebComic.PagePart { Pattern = LinkPattern, Reverse = true }, ImagePart())
					: WebComic.GetBrowseScraperPages(refresh: true, start, ImagePart(), new WebComic.PagePart { Pattern = LinkPattern });
				return pages.Take(count).Select(p => p.Url).ToList();
			}

			private WebComic.PagePart ImagePart()
			{
				return new WebComic.PagePart { Pattern = ImagePattern, MaximumMatches = ImageMaximumMatches };
			}
		}

		private class Tag
		{
			public string Name;

			public int Index;

			public Dictionary<string, string> Attributes;

			public string Inner;

			public string Attr(string name)
			{
				return Attributes.TryGetValue(name, out string v) ? v : string.Empty;
			}
		}

		private class Candidate
		{
			public Tag Tag;

			public string Url;

			public int Score;
		}

		private static readonly Regex rxImg = new Regex(@"<img\b(?<attrs>[^>]*)>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

		private static readonly Regex rxAnchor = new Regex(@"<a\b(?<attrs>[^>]*)>(?<inner>[\s\S]*?)</a\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

		private static readonly Regex rxLinkTag = new Regex(@"<link\b(?<attrs>[^>]*)>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

		private static readonly Regex rxAttr = new Regex(@"(?<name>[a-zA-Z_:][-a-zA-Z0-9_:.]*)\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s""'>]+))", RegexOptions.Compiled);

		private static readonly Regex rxTags = new Regex(@"<[^>]*>", RegexOptions.Compiled);

		private static readonly Regex rxTitle = new Regex(@"<title[^>]*>(?<t>[\s\S]*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

		private static readonly Regex rxOgImage = new Regex(@"<meta\b[^>]*\bproperty\s*=\s*[""']og:image[""'][^>]*\bcontent\s*=\s*[""'](?<v>[^""']+)|<meta\b[^>]*\bcontent\s*=\s*[""'](?<v>[^""']+)[""'][^>]*\bproperty\s*=\s*[""']og:image", RegexOptions.IgnoreCase | RegexOptions.Compiled);

		private static readonly string[] imageSourceAttributes = { "data-src", "data-lazy-src", "data-original", "src" };

		private static readonly Regex rxNotAStrip = new Regex(@"logo|banner|button|icon|avatar|sprite|header|footer|social|patreon|paypal|facebook|twitter|instagram|tumblr|discord|bluesky|rss|share|thumb|(?<![a-z])ad[sv]?[-_/.]|pixel|spacer|blank|loading|gravatar|emoji", RegexOptions.IgnoreCase | RegexOptions.Compiled);

		private static readonly Regex rxNavWord = new Regex(@"(^|[^a-z])(first|last|next|prev|previous|back|newest|latest|oldest|random|arrow|nav)([^a-z]|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

		private readonly Func<string, string> readPage;

		public WebComicDetector()
			: this(ReadPage)
		{
		}

		// For tests: a page reader that doesn't use the network
		public WebComicDetector(Func<string, string> readPage)
		{
			this.readPage = readPage;
		}

		// Reads a page fresh, and keeps it in the internet cache for the scraper that follows
		public static string ReadPage(string url)
		{
			string text = HttpAccess.ReadText(url);
			FileCache.Default?.AddText(url, text);
			return text;
		}

		// url: a comic page (ideally an early one) or an RSS/Atom feed. Throws with a readable message when it can't work it out.
		public Recipe Detect(string url, Action<string> progress = null)
		{
			return Detect(url, progress ?? (_ => { }), fromNewest: false);
		}

		private Recipe Detect(string url, Action<string> progress, bool fromNewest)
		{
			Uri uri = new Uri(url);
			progress("Reading " + uri);
			string text = readPage(uri.ToString());
			Recipe recipe = new Recipe();
			string pageUrl = uri.ToString();
			string pageText = text;
			List<string> feedItems = null;
			string feedTitle = null;
			if (TryReadFeed(text, out feedTitle, out feedItems))
			{
				if (feedItems.Count == 0)
				{
					throw new InvalidOperationException("The feed lists no pages.");
				}
				// The newest page may not have a "next" link yet: use the one before it when there is one
				pageUrl = MakeAbsolute(uri, feedItems[Math.Min(1, feedItems.Count - 1)]);
				progress("Reading " + pageUrl);
				pageText = readPage(pageUrl);
			}
			recipe.Name = CleanTitle(feedTitle ?? PageTitle(pageText) ?? uri.Host);
			recipe.WebSite = pageUrl;

			List<Candidate> images = ImageCandidates(pageText, new Uri(pageUrl)).ToList();
			if (images.Count == 0)
			{
				throw new InvalidOperationException("No pictures were found on " + pageUrl + ". The page may be built by JavaScript, which web comics can't read.");
			}
			Candidate next = BestLink(pageText, new Uri(pageUrl), NextScore);
			Candidate first = BestLink(pageText, new Uri(pageUrl), FirstScore);
			Candidate previous = BestLink(pageText, new Uri(pageUrl), PreviousScore);
			if (next == null && previous != null && feedItems == null && !fromNewest)
			{
				// The newest page has no "next" link yet: work it out on the page before it
				progress("This looks like the newest page, trying the one before it");
				Recipe older = Detect(previous.Url, progress, fromNewest: true);
				older.WebSite = pageUrl;
				return older;
			}

			// A second page to check the patterns on
			string otherUrl = next?.Url ?? previous?.Url;
			if (otherUrl == null && feedItems != null && feedItems.Count > 1)
			{
				otherUrl = feedItems.Select(i => MakeAbsolute(uri, i)).FirstOrDefault(i => i != pageUrl);
			}
			string otherText = null;
			if (otherUrl != null)
			{
				progress("Reading " + otherUrl);
				try
				{
					otherText = readPage(otherUrl);
				}
				catch
				{
					otherText = null;
				}
			}

			Candidate image = null;
			foreach (Candidate c in images.OrderByDescending(c => c.Score).Take(5))
			{
				string pattern = ImagePatterns(c, pageText).FirstOrDefault(p => WorksForImage(p, pageText, pageUrl, c.Url, otherText, otherUrl));
				if (pattern != null)
				{
					image = c;
					recipe.ImagePattern = pattern;
					break;
				}
			}
			if (image == null)
			{
				image = images.OrderByDescending(c => c.Score).First();
				recipe.ImagePattern = ImagePatterns(image, pageText).First();
				recipe.Notes.Add("The comic image pattern could not be checked on a second page: check the preview.");
			}
			if (Matches(recipe.ImagePattern, pageText, new Uri(pageUrl)).Count() == 1)
			{
				recipe.ImageMaximumMatches = 1;
			}

			if (next != null)
			{
				string nextPattern = LinkPatterns(next.Tag, "next").FirstOrDefault(p => WorksForLink(p, pageText, pageUrl, next.Url, otherText, otherUrl));
				if (nextPattern != null)
				{
					recipe.Mode = RecipeMode.FollowNextLinks;
					recipe.LinkPattern = nextPattern;
					recipe.StartUrl = pageUrl;
					if (first != null && first.Url != pageUrl)
					{
						recipe.StartUrl = first.Url;
					}
					else if (first == null)
					{
						recipe.Notes.Add("No link to the first page was found, so the comic starts at " + pageUrl + ". Paste the first page's address into First page to get the whole archive.");
					}
					return recipe;
				}
			}
			if (feedItems != null)
			{
				recipe.Mode = RecipeMode.FeedItems;
				recipe.StartUrl = uri.ToString();
				recipe.LinkPattern = FeedItemPattern(text);
				recipe.Notes.Add("No working \"next\" link was found, so the feed is read instead: the comic only has the pages the feed still lists, and older ones drop off as the feed moves on.");
				return recipe;
			}
			throw new InvalidOperationException("No \"next\" link was found on " + pageUrl + ". Try the address of an older comic page (not the newest), or of the comic's RSS feed.");
		}

		#region Feeds

		private static bool TryReadFeed(string text, out string title, out List<string> items)
		{
			title = null;
			items = null;
			string t = text.TrimStart('﻿', ' ', '\t', '\r', '\n');
			if (!t.StartsWith("<?xml") && !t.StartsWith("<rss") && !t.StartsWith("<feed") && !t.StartsWith("<rdf"))
			{
				return false;
			}
			XDocument doc;
			try
			{
				doc = XDocument.Parse(t);
			}
			catch
			{
				return false;
			}
			string root = doc.Root?.Name.LocalName.ToLowerInvariant();
			if (root != "rss" && root != "feed" && root != "rdf")
			{
				return false;
			}
			XElement channel = doc.Root.Elements().FirstOrDefault(e => e.Name.LocalName == "channel") ?? doc.Root;
			title = channel.Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value.Trim();
			items = new List<string>();
			foreach (XElement item in doc.Descendants().Where(e => e.Name.LocalName == "item" || e.Name.LocalName == "entry"))
			{
				string link = null;
				foreach (XElement l in item.Elements().Where(e => e.Name.LocalName == "link"))
				{
					string rel = (string)l.Attribute("rel");
					string href = (string)l.Attribute("href");
					if (!string.IsNullOrEmpty(href) && (rel == null || rel == "alternate"))
					{
						link = href;
						break;
					}
					if (string.IsNullOrWhiteSpace(href) && !string.IsNullOrWhiteSpace(l.Value))
					{
						link = l.Value.Trim();
						break;
					}
				}
				if (!string.IsNullOrEmpty(link))
				{
					items.Add(link);
				}
			}
			return true;
		}

		// An item's page link in the feed's own markup (RSS <link>url</link>, or Atom <link href="url"/>)
		private static string FeedItemPattern(string feedText)
		{
			if (Regex.IsMatch(feedText, @"<entry\b", RegexOptions.IgnoreCase))
			{
				return @"<entry\b[\s\S]*?<link\b(?![^>]*\brel=[""'](?!alternate)[^""']*[""'])[^>]*\bhref=[""'](?<link>[^""']+)";
			}
			return @"<item\b[\s\S]*?<link>\s*(?:<!\[CDATA\[)?(?<link>[^<\]\s]+)";
		}

		#endregion

		#region Images

		private IEnumerable<Candidate> ImageCandidates(string text, Uri pageUri)
		{
			string ogImage = rxOgImage.Match(text) is Match og && og.Success ? SafeAbsolute(pageUri, og.Groups["v"].Value) : null;
			foreach (Match m in rxImg.Matches(text))
			{
				Tag tag = MakeTag("img", m.Index, m.Groups["attrs"].Value, null);
				string src = imageSourceAttributes.Select(tag.Attr).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s) && !s.StartsWith("data:"));
				if (src == null)
				{
					continue;
				}
				string url = SafeAbsolute(pageUri, src);
				if (url == null)
				{
					continue;
				}
				yield return new Candidate { Tag = tag, Url = url, Score = ImageScore(tag, src, url, ogImage, text) };
			}
		}

		private static int ImageScore(Tag tag, string src, string url, string ogImage, string text)
		{
			int score = 0;
			string marks = (tag.Attr("id") + " " + tag.Attr("class")).ToLowerInvariant();
			if (Regex.IsMatch(marks, @"comic|strip"))
			{
				score += 50;
			}
			if (ContainerMark(text, tag.Index) != null)
			{
				score += 40;
			}
			if (url == ogImage)
			{
				score += 30;
			}
			string file = FileName(src);
			if (Regex.IsMatch(src, @"comic|strip", RegexOptions.IgnoreCase))
			{
				score += 20;
			}
			if (Regex.IsMatch(file, @"\d{4,}"))
			{
				score += 15;
			}
			if (rxNotAStrip.IsMatch(src) || rxNavWord.IsMatch(file))
			{
				score -= 60;
			}
			if (src.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
			{
				score -= 40;
			}
			int.TryParse(Regex.Match(tag.Attr("width"), @"^\d+").Value, out int w);
			int.TryParse(Regex.Match(tag.Attr("height"), @"^\d+").Value, out int h);
			if ((w > 0 && w < 120) || (h > 0 && h < 120))
			{
				score -= 50;
			}
			else if (w * h >= 250000)
			{
				score += 30;
			}
			else if (w >= 500 || h >= 500)
			{
				score += 15;
			}
			if (!string.IsNullOrWhiteSpace(tag.Attr("title")) || tag.Attr("alt").Length > 15)
			{
				score += 5;
			}
			return score;
		}

		// An id or class with "comic" in it on one of the tags just before the image (<div id="comic"><img ...>)
		private static string ContainerMark(string text, int index)
		{
			int from = Math.Max(0, index - 400);
			string before = text.Substring(from, index - from);
			MatchCollection marks = Regex.Matches(before, @"<(?!img\b|a\b)\w+\b[^>]*\b(?<attr>id|class)\s*=\s*[""'](?<v>[^""']*\b(?:comic|strip)[^""']*)[""'][^>]*>", RegexOptions.IgnoreCase);
			if (marks.Count == 0)
			{
				return null;
			}
			Match last = marks[marks.Count - 1];
			string between = before.Substring(last.Index + last.Length);
			// Only markup in between: no text, and not a closed container
			if (rxTags.Replace(between, string.Empty).Trim().Length > 0 || Regex.IsMatch(between, @"</div|</section|</article|</p>", RegexOptions.IgnoreCase))
			{
				return null;
			}
			return last.Groups["attr"].Value.ToLowerInvariant() + "=" + last.Groups["v"].Value;
		}

		// Patterns for the chosen image, most specific first
		private static IEnumerable<string> ImagePatterns(Candidate c, string text)
		{
			string srcAttr = imageSourceAttributes.First(a => !string.IsNullOrWhiteSpace(c.Tag.Attr(a)) && !c.Tag.Attr(a).StartsWith("data:"));
			string capture = $@"\b{Regex.Escape(srcAttr)}\s*=\s*[""']?(?<link>[^""'\s>]+)";
			string id = c.Tag.Attr("id");
			if (id.Length > 0 && !Regex.IsMatch(id, @"\d{3,}"))
			{
				yield return $@"<img\b(?=[^>]*\bid\s*=\s*[""']?{Regex.Escape(id)}[""'\s>])[^>]*{capture}";
			}
			foreach (string cls in c.Tag.Attr("class").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(k => Regex.IsMatch(k, @"comic|strip", RegexOptions.IgnoreCase)))
			{
				yield return $@"<img\b(?=[^>]*\bclass\s*=\s*[""'][^""']*\b{Regex.Escape(cls)}\b)[^>]*{capture}";
			}
			string container = ContainerMark(text, c.Tag.Index);
			if (container != null)
			{
				string[] kv = container.Split(new[] { '=' }, 2);
				string token = kv[0] == "id" ? Regex.Escape(kv[1]) : Regex.Escape(kv[1].Split(' ').First(k => Regex.IsMatch(k, @"comic|strip", RegexOptions.IgnoreCase)));
				string attr = kv[0] == "id" ? $@"\bid\s*=\s*[""']{token}[""']" : $@"\bclass\s*=\s*[""'][^""']*\b{token}\b[^""']*[""']";
				yield return $@"{attr}[^>]*>(?:\s*<(?!img\b)[^>]+>)*?\s*<img\b[^>]*{capture}";
			}
			// The folder the strips are in, with date folders (2024/05/) left open
			string src = c.Tag.Attr(srcAttr);
			int slash = src.LastIndexOf('/');
			if (slash > 0)
			{
				string folder = src.Substring(0, slash + 1);
				string pattern = Regex.Escape(folder);
				pattern = Regex.Replace(pattern, @"(?<=/)\d+(?=/)", @"\d+");
				yield return $@"<img\b[^>]*\b{Regex.Escape(srcAttr)}\s*=\s*[""']?(?<link>{pattern}[^""'\s>]+)";
			}
		}

		private bool WorksForImage(string pattern, string text, string pageUrl, string expected, string otherText, string otherUrl)
		{
			List<string> found = Matches(pattern, text, new Uri(pageUrl)).ToList();
			if (found.Count == 0 || found[0] != expected || found.Count > 3)
			{
				return false;
			}
			if (otherText == null)
			{
				return true;
			}
			List<string> other = Matches(pattern, otherText, new Uri(otherUrl)).ToList();
			return other.Count > 0 && other[0] != expected;
		}

		#endregion

		#region Links

		private Candidate BestLink(string text, Uri pageUri, Func<Tag, int> score)
		{
			List<Candidate> list = new List<Candidate>();
			foreach (Match m in rxAnchor.Matches(text))
			{
				list.Add(Link(MakeTag("a", m.Index, m.Groups["attrs"].Value, m.Groups["inner"].Value), pageUri, score));
			}
			foreach (Match m in rxLinkTag.Matches(text))
			{
				list.Add(Link(MakeTag("link", m.Index, m.Groups["attrs"].Value, string.Empty), pageUri, score));
			}
			return list.Where(c => c != null && c.Score > 0).OrderByDescending(c => c.Score).FirstOrDefault();
		}

		private static Candidate Link(Tag tag, Uri pageUri, Func<Tag, int> score)
		{
			string href = tag.Attr("href");
			if (string.IsNullOrWhiteSpace(href) || href.StartsWith("#") || href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
			{
				return null;
			}
			string url = SafeAbsolute(pageUri, href);
			if (url == null || url == pageUri.ToString() || new Uri(url).Host != pageUri.Host)
			{
				return null;
			}
			if (tag.Name == "link" && !Regex.IsMatch(tag.Attr("rel"), @"\b(next|prev|previous|first|start)\b", RegexOptions.IgnoreCase))
			{
				return null;
			}
			return new Candidate { Tag = tag, Url = url, Score = score(tag) };
		}

		// The words a link shows: its text, its title, and the name and alt text of a button picture
		private static string LinkWords(Tag tag)
		{
			string inner = tag.Inner ?? string.Empty;
			string imgs = string.Join(" ", rxImg.Matches(inner).Cast<Match>().Select(m =>
			{
				Tag img = MakeTag("img", 0, m.Groups["attrs"].Value, null);
				return FileName(img.Attr("src")) + " " + img.Attr("alt") + " " + img.Attr("title");
			}));
			string words = System.Net.WebUtility.HtmlDecode(rxTags.Replace(inner, " ")) + " " + tag.Attr("title") + " " + tag.Attr("aria-label") + " " + imgs;
			return words.ToLowerInvariant();
		}

		private static string Marks(Tag tag)
		{
			return (tag.Attr("id") + " " + tag.Attr("class")).ToLowerInvariant();
		}

		private static int NextScore(Tag tag)
		{
			return DirectionScore(tag, @"next", @"›|»|>|→|▶|►", @"last|latest|newest|end|random|first|prev|back");
		}

		private static int PreviousScore(Tag tag)
		{
			return DirectionScore(tag, @"prev|previous|back", @"‹|«|<|←|◀|◄", @"first|oldest|next|last");
		}

		private static int FirstScore(Tag tag)
		{
			return DirectionScore(tag, @"first|oldest|beginning|start", @"««|<<|\|<|⏮", @"last|latest|newest|next|prev");
		}

		private static int DirectionScore(Tag tag, string word, string symbols, string against)
		{
			int score = 0;
			string rel = tag.Attr("rel").ToLowerInvariant();
			string marks = Marks(tag);
			string words = LinkWords(tag);
			string w = $@"(^|[^a-z])({word})([^a-z]|$)";
			if (Regex.IsMatch(rel, w))
			{
				score += 100;
			}
			if (Regex.IsMatch(marks, w))
			{
				score += 60;
			}
			if (Regex.IsMatch(words, w))
			{
				score += 50;
			}
			else if (Regex.IsMatch(words.Trim(), $"^({symbols})+$"))
			{
				score += 30;
			}
			string a = $@"(^|[^a-z])({against})([^a-z]|$)";
			if (score > 0 && (Regex.IsMatch(words, a) || Regex.IsMatch(marks, a)) && !Regex.IsMatch(rel, w))
			{
				score -= 80;
			}
			return score;
		}

		// Patterns for a chosen link, most specific first
		private static IEnumerable<string> LinkPatterns(Tag tag, string word)
		{
			const string capture = @"\bhref\s*=\s*[""']?(?<link>[^""'\s>]+)";
			string rel = tag.Attr("rel");
			if (Regex.IsMatch(rel, $@"\b{word}\b", RegexOptions.IgnoreCase))
			{
				yield return $@"<(?:a|link)\b(?=[^>]*\brel\s*=\s*[""']?[^""'>]*\b{word}\b)[^>]*{capture}";
			}
			string id = tag.Attr("id");
			if (id.Length > 0 && !Regex.IsMatch(id, @"\d{3,}"))
			{
				yield return $@"<a\b(?=[^>]*\bid\s*=\s*[""']?{Regex.Escape(id)}[""'\s>])[^>]*{capture}";
			}
			foreach (string cls in tag.Attr("class").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(k => k.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0))
			{
				yield return $@"<a\b(?=[^>]*\bclass\s*=\s*[""'][^""']*\b{Regex.Escape(cls)}\b)[^>]*{capture}";
			}
			string title = tag.Attr("title");
			if (title.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0)
			{
				yield return $@"<a\b(?=[^>]*\btitle\s*=\s*[""']{Regex.Escape(title)}[""'])[^>]*{capture}";
			}
			string inner = tag.Inner ?? string.Empty;
			Match img = rxImg.Match(inner);
			if (img.Success)
			{
				Tag button = MakeTag("img", 0, img.Groups["attrs"].Value, null);
				string file = FileName(button.Attr("src"));
				if (file.Length > 0)
				{
					yield return $@"<a\b[^>]*{capture}[^>]*>\s*(?:<(?!/?a\b)[^>]+>\s*)*?<img\b[^>]*\bsrc\s*=\s*[""']?[^""'\s>]*\b{Regex.Escape(file)}[""'\s>]";
				}
				string alt = button.Attr("alt");
				if (alt.Length > 0)
				{
					yield return $@"<a\b[^>]*{capture}[^>]*>\s*(?:<(?!/?a\b)[^>]+>\s*)*?<img\b[^>]*\balt\s*=\s*[""']{Regex.Escape(alt)}[""']";
				}
			}
			string text = rxTags.Replace(inner, string.Empty).Trim();
			if (text.Length > 0 && text.Length < 40)
			{
				yield return $@"<a\b[^>]*{capture}[^>]*>\s*(?:<(?!/?a\b)[^>]+>\s*)*{Regex.Escape(text)}\s*(?:<(?!/?a\b)[^>]+>\s*)*</a";
			}
		}

		private bool WorksForLink(string pattern, string text, string pageUrl, string expected, string otherText, string otherUrl)
		{
			List<string> found = Matches(pattern, text, new Uri(pageUrl)).ToList();
			if (found.Count == 0 || found[0] != expected)
			{
				return false;
			}
			if (otherText == null)
			{
				return true;
			}
			List<string> other = Matches(pattern, otherText, new Uri(otherUrl)).ToList();
			if (otherUrl == expected)
			{
				// The next page: its next link leads on again, or there is none if it is the newest page
				return other.Count == 0 || (other[0] != expected && other[0] != pageUrl);
			}
			// The previous page: its next link leads back to this page
			return other.Count > 0 && other[0] == pageUrl;
		}

		#endregion

		#region Helpers

		// What ComicRack's scraper will make of a pattern (same regex options and the same clean up)
		public static IEnumerable<string> Matches(string pattern, string text, Uri pageUri)
		{
			Regex rx;
			try
			{
				rx = new Regex(pattern, RegexOptions.IgnoreCase);
			}
			catch (ArgumentException)
			{
				yield break;
			}
			foreach (Match m in rx.Matches(text))
			{
				string v = m.Groups["link"].Success && m.Groups["link"].Value.Length > 0 ? m.Groups["link"].Value : m.Value;
				v = v.Replace("\"", string.Empty).Replace("'", string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty).Replace("&amp;", "&");
				string url = SafeAbsolute(pageUri, v);
				if (url != null)
				{
					yield return url;
				}
			}
		}

		private static Tag MakeTag(string name, int index, string attrs, string inner)
		{
			Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (Match a in rxAttr.Matches(attrs))
			{
				string key = a.Groups["name"].Value;
				if (!d.ContainsKey(key))
				{
					d[key] = a.Groups["v"].Value.Trim();
				}
			}
			return new Tag { Name = name, Index = index, Attributes = d, Inner = inner };
		}

		private static string FileName(string src)
		{
			string s = (src ?? string.Empty).Split('?', '#')[0];
			int slash = s.LastIndexOf('/');
			return slash >= 0 ? s.Substring(slash + 1) : s;
		}

		private static string SafeAbsolute(Uri baseUri, string relative)
		{
			try
			{
				return MakeAbsolute(baseUri, System.Net.WebUtility.HtmlDecode(relative.Trim()));
			}
			catch (UriFormatException)
			{
				return null;
			}
		}

		private static string MakeAbsolute(Uri baseUri, string relative)
		{
			return new Uri(baseUri, relative).ToString();
		}

		private static string PageTitle(string text)
		{
			Match m = rxTitle.Match(text);
			return m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups["t"].Value).Trim() : null;
		}

		// "VG Cats - Comic #402" -> "VG Cats"
		private static string CleanTitle(string title)
		{
			string t = Regex.Replace(title ?? string.Empty, @"\s+", " ").Trim();
			string[] parts = Regex.Split(t, @"\s+[-|:–—»]\s+");
			if (parts.Length > 1)
			{
				// The part that names one page ("Page 4", "Comic #402", "Episode 12") is not the comic's name
				t = parts.OrderBy(p => (Regex.IsMatch(p, @"\d") ? 2 : 0) + (Regex.IsMatch(p, @"\b(page|episode|chapter|issue|part)\b|#", RegexOptions.IgnoreCase) ? 1 : 0)).ThenBy(p => p.Length).First();
			}
			return t.Length == 0 ? "Web Comic" : t;
		}

		#endregion
	}
}
