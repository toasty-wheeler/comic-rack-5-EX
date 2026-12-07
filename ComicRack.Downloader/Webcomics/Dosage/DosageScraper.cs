using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.XPath;
using System.Xml.Xsl;
using HtmlAgilityPack;
using Newtonsoft.Json.Linq;

namespace cYo.Projects.ComicRack.Downloader.Webcomics.Dosage
{
	// One strip: its page and image(s)
	public class DosageStrip
	{
		public string PageUrl { get; set; }

		public string Title { get; set; }

		public List<string> Images { get; set; } = new List<string>();
	}

	// Reads a webcomic the way dosage does: from the newest strip back through the "previous"
	// links, taking the images its searches find on each page. Like dosage it waits between
	// requests to the same site and stays away from sites whose robots.txt excludes dosage.
	public class DosageScraper
	{
		private readonly HttpSession session;

		// Says who is asking, in the form dosage uses ("Mozilla/5.0 (compatible; Dosage/3.3; +url)")
		public const string UserAgent = "Mozilla/5.0 (compatible; ComicRack-CE; +https://github.com/maforget/ComicRackCE)";

		public DosageComic Comic { get; }

		public DosageScraper(DosageComic comic, HttpSession session = null)
		{
			Comic = comic ?? throw new ArgumentNullException(nameof(comic));
			this.session = session ?? new HttpSession { UserAgent = UserAgent };
		}

		#region Pages

		private class Page
		{
			public string Url { get; set; }

			public string Html { get; set; }

			public HtmlDocument Document { get; set; }

			// Links in regex searches are relative to <base href> when the page has one
			public string BaseUrl { get; set; }
		}

		// HTML attributes holding links; lxml makes them absolute before dosage's XPaths run
		private static readonly string[] linkAttributes = { "src", "href", "data", "action", "background", "cite", "classid", "codebase", "longdesc", "profile", "archive", "dynsrc", "lowsrc" };

		private static readonly Regex baseSearch = new Regex(@"(?i)<\s*base\s+[^>]*href\s*=\s*[""']([^""']*)[""']");

		private Page Load(string url, CancellationToken cancel)
		{
			RobotsCheck(url, cancel);
			Throttle(url, cancel);
			HttpResult r = session.Request("GET", url, null, null, null, null, true, cancel);
			if (!r.IsSuccess)
			{
				if (ModuleScript.IsBotChallenge(r))
				{
					throw new WebcomicException($"{UrlUtility.Host(url)} answered with a Cloudflare bot check, which ComicRack can't pass.");
				}
				throw new WebcomicException($"HTTP {r.StatusCode} {r.StatusDescription} ({url})");
			}
			string pageUrl = string.IsNullOrEmpty(r.Url) ? url : r.Url;
			Page page = new Page { Url = pageUrl, Html = r.Text ?? string.Empty };
			if (Comic.IsXPath)
			{
				HtmlDocument doc = new HtmlDocument();
				doc.LoadHtml(page.Html);
				foreach (HtmlNode node in doc.DocumentNode.Descendants().Where(n => n.HasAttributes))
				{
					foreach (HtmlAttribute a in node.Attributes)
					{
						if (Array.IndexOf(linkAttributes, a.Name) >= 0 && !string.IsNullOrWhiteSpace(a.Value))
						{
							a.Value = Absolute(a.Value, pageUrl);
						}
					}
				}
				page.Document = doc;
			}
			else
			{
				Match m = baseSearch.Match(page.Html);
				page.BaseUrl = m.Success ? Absolute(m.Groups[1].Value, pageUrl) : pageUrl;
			}
			return page;
		}

		private static string Absolute(string link, string baseUrl)
		{
			string s = WebUtility.HtmlDecode(link).Trim();
			if (s.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || s.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
			{
				return s;
			}
			try
			{
				return UrlUtility.Resolve(s, baseUrl);
			}
			catch (Exception)
			{
				return s;
			}
		}

		// Values the searches find on the page: links (or JSON text for ImageJson). Like dosage,
		// stops after the first search that matched, except for strips with several images.
		private List<string> Search(Page page, IList<string> searches, bool allSearches)
		{
			List<string> found = new List<string>();
			if (searches == null)
			{
				return found;
			}
			foreach (string search in searches)
			{
				int before = found.Count;
				try
				{
					if (Comic.IsXPath)
					{
						SearchXPath(page, search, found);
					}
					else
					{
						foreach (Match m in new Regex(search).Matches(page.Html))
						{
							string value = m.Groups.Count > 1 ? m.Groups[1].Value : m.Value;
							if (!string.IsNullOrWhiteSpace(value))
							{
								found.Add(Absolute(value, page.BaseUrl));
							}
						}
					}
				}
				catch (Exception e) when (e is XPathException || e is ArgumentException)
				{
					// A search .NET can't run (a Python-only construct): try the next one
					continue;
				}
				if (found.Count > before && !allSearches)
				{
					break;
				}
			}
			return found;
		}

		private static void SearchXPath(Page page, string search, List<string> found)
		{
			XPathExpression expr = XPathExpression.Compile(search);
			expr.SetContext(new DosageXPathContext());
			object result = page.Document.CreateNavigator().Evaluate(expr);
			if (result is XPathNodeIterator nodes)
			{
				while (nodes.MoveNext())
				{
					XPathNavigator n = nodes.Current;
					string value = null;
					if (n.NodeType == XPathNodeType.Element)
					{
						foreach (string attribute in linkAttributes)
						{
							string v = n.GetAttribute(attribute, string.Empty);
							if (!string.IsNullOrEmpty(v))
							{
								value = v;
								break;
							}
						}
					}
					else
					{
						value = n.Value;
					}
					if (!string.IsNullOrWhiteSpace(value))
					{
						found.Add(value.Trim());
					}
				}
			}
			else if (result is string s && !string.IsNullOrWhiteSpace(s))
			{
				found.Add(s.Trim());
			}
		}

		private string First(Page page, IList<string> searches)
		{
			return Search(page, searches, false).FirstOrDefault();
		}

		private List<string> Images(Page page)
		{
			List<string> urls = Search(page, Comic.ImageSearch, Comic.MultipleImagesPerStrip);
			if (!string.IsNullOrEmpty(Comic.ImageJson))
			{
				urls = urls.Select(json =>
				{
					try
					{
						string url = JObject.Parse(json)[Comic.ImageJson]?.ToString();
						return string.IsNullOrEmpty(url) ? null : Absolute(url, page.Url);
					}
					catch (Exception)
					{
						return null;
					}
				}).Where(u => u != null).ToList();
			}
			urls = urls.Where(u => u.StartsWith("http", StringComparison.OrdinalIgnoreCase) || u.StartsWith("data:", StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
			if (urls.Count > 1 && !Comic.MultipleImagesPerStrip)
			{
				urls = urls.Take(1).ToList();
			}
			return urls;
		}

		private static string Title(Page page)
		{
			string title = page.Document != null
				? page.Document.DocumentNode.SelectSingleNode("//title")?.InnerText
				: Regex.Match(page.Html, @"(?is)<title[^>]*>(.*?)</title>").Groups[1].Value;
			title = Regex.Replace(WebUtility.HtmlDecode(title ?? string.Empty), @"\s+", " ").Trim();
			return title.Length > 200 ? title.Substring(0, 200) : title;
		}

		#endregion

		#region Walking

		// The page of the newest strip
		public string FindLatestUrl(CancellationToken cancel)
		{
			switch (Comic.Start)
			{
				case "indirect":
				{
					Page page = Load(Comic.StartUrl ?? Comic.Url, cancel);
					return First(page, Comic.LatestSearch) ?? throw new WebcomicException("The newest strip was not found on " + page.Url + " (the site may have changed)");
				}
				case "bounce":
				{
					Page page = Load(Comic.Url, cancel);
					string prev = First(page, Comic.PrevSearch);
					if (prev == null)
					{
						return Comic.Url;
					}
					Page before = Load(prev, cancel);
					return First(before, Comic.NextSearch) ?? Comic.Url;
				}
				default:
					return Comic.Url;
			}
		}

		// Reads one strip page; prevUrl is the previous strip (null at the first one)
		public DosageStrip Read(string pageUrl, CancellationToken cancel, out string prevUrl)
		{
			Page page = Load(pageUrl, cancel);
			prevUrl = IsFirst(pageUrl) || IsFirst(page.Url) ? null : First(page, Comic.PrevSearch);
			return new DosageStrip { PageUrl = pageUrl, Title = Title(page), Images = Images(page) };
		}

		// Strips from startUrl (null: the newest) backwards, at most max pages. Pages without
		// images (blog posts, videos) are passed over but count towards max.
		// Why the last Walk ended before reaching the first strip or max (null: it didn't)
		public string StoppedBy { get; private set; }

		public IEnumerable<DosageStrip> Walk(string startUrl, int max, CancellationToken cancel)
		{
			StoppedBy = null;
			string url = startUrl ?? FindLatestUrl(cancel);
			HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			for (int pages = 0; url != null && pages < max; pages++)
			{
				cancel.ThrowIfCancellationRequested();
				seen.Add(Normalize(url));
				DosageStrip strip;
				string prev;
				try
				{
					strip = Read(url, cancel, out prev);
				}
				catch (WebcomicException e) when (pages > 0)
				{
					// A dead "previous" link on an older page ends the walk; the newer strips stand
					StoppedBy = e.Message;
					yield break;
				}
				if (strip.Images.Count > 0)
				{
					yield return strip;
				}
				url = prev != null && !seen.Contains(Normalize(prev)) ? prev : null;
			}
		}

		// The page title without the comic's name when the page repeats it ("xkcd: Foo" -> "Foo");
		// the page address when nothing else is left
		public static string ShortTitle(DosageComic comic, DosageStrip strip)
		{
			string title = strip.Title ?? string.Empty;
			string name = comic.Title;
			string squashed = Regex.Replace(name, @"[^\p{L}\p{N}]", string.Empty);
			bool IsName(string part)
			{
				string p = Regex.Replace(part, @"[^\p{L}\p{N}]", string.Empty);
				return p.Length > 0 && (p.Equals(squashed, StringComparison.OrdinalIgnoreCase) || squashed.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0 || p.IndexOf(squashed, StringComparison.OrdinalIgnoreCase) >= 0);
			}
			foreach (string sep in new[] { " - ", " | ", ": ", " – ", " — ", " :: ", " » " })
			{
				string[] parts = title.Split(new[] { sep }, StringSplitOptions.RemoveEmptyEntries);
				if (parts.Length > 1)
				{
					string rest = string.Join(sep, parts.Where(p => !IsName(p.Trim()) && !IsGeneric(p)).ToArray()).Trim();
					if (rest.Length > 0 && rest.Length < title.Length)
					{
						title = rest;
						break;
					}
				}
			}
			if (title.Length == 0 || IsName(title) || IsGeneric(title))
			{
				title = StripLabel(strip);
			}
			return title;
		}

		private static string Unpadded(string digits)
		{
			string s = digits.TrimStart('0');
			return s.Length == 0 ? "0" : s;
		}

		// Page titles that say nothing about the strip
		private static bool IsGeneric(string title)
		{
			return Regex.IsMatch(title.Trim(), @"^(home|index|main|latest|newest|current|comics?|strips?|archives?|welcome|front ?page|webcomic|a webcomic|(written and drawn |created )?by .+)$", RegexOptions.IgnoreCase);
		}

		// "#1234" from the page address or the image's file name, else the page's path
		public static string StripLabel(DosageStrip strip)
		{
			string tail = Uri.TryCreate(strip.PageUrl, UriKind.Absolute, out Uri uri) ? (uri.AbsolutePath.Trim('/') + uri.Query).Trim() : strip.PageUrl ?? string.Empty;
			Match date = Regex.Match(tail, @"(?<!\d)((?:19|20)\d\d)[/-]?(0[1-9]|1[0-2])[/-]?([0-2]\d|3[01])(?!\d)");
			if (date.Success)
			{
				return $"{date.Groups[1].Value}-{date.Groups[2].Value}-{date.Groups[3].Value}";
			}
			Match number = Regex.Match(tail, @"(\d+)(?!.*\d)");
			if (number.Success)
			{
				return "#" + Unpadded(number.Groups[1].Value);
			}
			string image = strip.Images.Count > 0 && Uri.TryCreate(strip.Images[0], UriKind.Absolute, out Uri img) ? Path.GetFileNameWithoutExtension(img.AbsolutePath) : string.Empty;
			number = Regex.Match(image, @"(\d+)(?!.*\d)");
			if (number.Success)
			{
				return "#" + Unpadded(number.Groups[1].Value);
			}
			return tail.Length > 0 ? tail : "Newest strip";
		}

		private bool IsFirst(string url)
		{
			return Comic.FirstStripUrl != null && Normalize(Comic.FirstStripUrl) == Normalize(url);
		}

		// archive.org snapshot prefixes, scheme and trailing slashes don't make another page
		private static string Normalize(string url)
		{
			string s = Regex.Replace(url ?? string.Empty, @"^https?://web\.archive\.org/web/[^/]+/", string.Empty, RegexOptions.IgnoreCase);
			s = Regex.Replace(s, @"^https?://", string.Empty, RegexOptions.IgnoreCase);
			return s.TrimEnd('/');
		}

		#endregion

		#region Politeness

		private static readonly Dictionary<string, DateTime> nextRequest = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

		private static readonly Random random = new Random();

		// dosage waits up to 0.3 s between requests to a site (3-5 s for GoComics); a little more here
		private static void Throttle(string url, CancellationToken cancel)
		{
			string host = UrlUtility.Host(url);
			TimeSpan wait;
			lock (nextRequest)
			{
				DateTime now = DateTime.UtcNow;
				DateTime next = nextRequest.TryGetValue(host, out DateTime n) && n > now ? n : now;
				wait = next - now;
				bool slow = host.EndsWith("gocomics.com", StringComparison.OrdinalIgnoreCase);
				double gap;
				lock (random)
				{
					gap = slow ? 3.0 + random.NextDouble() * 2.0 : 0.5 + random.NextDouble() * 0.5;
				}
				nextRequest[host] = next + TimeSpan.FromSeconds(gap);
			}
			if (wait > TimeSpan.Zero && cancel.WaitHandle.WaitOne(wait))
			{
				cancel.ThrowIfCancellationRequested();
			}
		}

		private static readonly Dictionary<string, List<(bool Allow, string Path)>> robots = new Dictionary<string, List<(bool, string)>>(StringComparer.OrdinalIgnoreCase);

		// Sites opt out of dosage in robots.txt ("User-agent: Dosage"). Like dosage, general
		// rules ("User-agent: *") aren't applied: this reads single pages at a human pace.
		private void RobotsCheck(string url, CancellationToken cancel)
		{
			if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri))
			{
				return;
			}
			string root = uri.GetLeftPart(UriPartial.Authority);
			List<(bool Allow, string Path)> rules;
			lock (robots)
			{
				robots.TryGetValue(root, out rules);
			}
			if (rules == null)
			{
				rules = new List<(bool, string)>();
				try
				{
					HttpResult r = session.Request("GET", root + "/robots.txt", null, null, null, null, true, cancel);
					if (r.IsSuccess && r.Text != null)
					{
						rules = ParseRobots(r.Text);
					}
				}
				catch (OperationCanceledException)
				{
					throw;
				}
				catch (Exception)
				{
				}
				lock (robots)
				{
					robots[root] = rules;
				}
			}
			string path = uri.PathAndQuery;
			(bool Allow, string Path) match = rules.Where(r => r.Path.Length > 0 && path.StartsWith(r.Path, StringComparison.Ordinal))
				.OrderByDescending(r => r.Path.Length).FirstOrDefault();
			if (match.Path != null && !match.Allow)
			{
				throw new WebcomicException($"{uri.Host} asks comic downloaders like dosage not to read its pages (robots.txt), so ComicRack doesn't.");
			}
		}

		internal static List<(bool Allow, string Path)> ParseRobots(string text)
		{
			List<(bool, string)> rules = new List<(bool, string)>();
			bool groupApplies = false;
			bool inAgents = false;
			foreach (string raw in text.Split('\n'))
			{
				string line = raw.Split('#')[0].Trim();
				int colon = line.IndexOf(':');
				if (colon <= 0)
				{
					continue;
				}
				string key = line.Substring(0, colon).Trim().ToLowerInvariant();
				string value = line.Substring(colon + 1).Trim();
				if (key == "user-agent")
				{
					bool applies = value.IndexOf("dosage", StringComparison.OrdinalIgnoreCase) >= 0 || value.IndexOf("comicrack", StringComparison.OrdinalIgnoreCase) >= 0;
					groupApplies = inAgents ? groupApplies || applies : applies;
					inAgents = true;
					continue;
				}
				inAgents = false;
				if (groupApplies && (key == "disallow" || key == "allow"))
				{
					rules.Add((key == "allow", value));
				}
			}
			return rules;
		}

		#endregion

		#region XPath functions

		// dosage's XPath extensions: d:class("name") and EXSLT re:test(text, pattern, flags)
		private sealed class DosageXPathContext : XsltContext
		{
			private const string DosageNs = "https://dosage.rocks/xpath";

			private const string RegexNs = "http://exslt.org/regular-expressions";

			public DosageXPathContext()
				: base(new NameTable())
			{
				AddNamespace("d", DosageNs);
				AddNamespace("re", RegexNs);
			}

			public override bool Whitespace => true;

			public override int CompareDocument(string baseUri, string nextbaseUri) => 0;

			public override bool PreserveWhitespace(XPathNavigator node) => true;

			public override IXsltContextFunction ResolveFunction(string prefix, string name, XPathResultType[] argTypes)
			{
				string ns = LookupNamespace(prefix);
				if (ns == DosageNs && name == "class")
				{
					return new ClassFunction();
				}
				if (ns == RegexNs && name == "test")
				{
					return new RegexTestFunction();
				}
				throw new XPathException($"Unknown XPath function {prefix}:{name}");
			}

			public override IXsltContextVariable ResolveVariable(string prefix, string name)
			{
				throw new XPathException($"Unknown XPath variable ${prefix}:{name}");
			}

			internal static string AsString(object arg)
			{
				switch (arg)
				{
					case XPathNodeIterator it:
						return it.MoveNext() ? it.Current.Value : string.Empty;
					case XPathNavigator nav:
						return nav.Value;
					case null:
						return string.Empty;
					default:
						return Convert.ToString(arg, System.Globalization.CultureInfo.InvariantCulture);
				}
			}
		}

		// True when the context element has the class
		private sealed class ClassFunction : IXsltContextFunction
		{
			public int Minargs => 1;

			public int Maxargs => 1;

			public XPathResultType ReturnType => XPathResultType.Boolean;

			public XPathResultType[] ArgTypes => new[] { XPathResultType.String };

			public object Invoke(XsltContext xsltContext, object[] args, XPathNavigator docContext)
			{
				string wanted = DosageXPathContext.AsString(args[0]);
				string classes = docContext.GetAttribute("class", string.Empty) ?? string.Empty;
				return classes.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Contains(wanted);
			}
		}

		private sealed class RegexTestFunction : IXsltContextFunction
		{
			public int Minargs => 2;

			public int Maxargs => 3;

			public XPathResultType ReturnType => XPathResultType.Boolean;

			public XPathResultType[] ArgTypes => new[] { XPathResultType.String, XPathResultType.String, XPathResultType.String };

			public object Invoke(XsltContext xsltContext, object[] args, XPathNavigator docContext)
			{
				string flags = args.Length > 2 ? DosageXPathContext.AsString(args[2]) : string.Empty;
				RegexOptions options = flags.Contains("i") ? RegexOptions.IgnoreCase : RegexOptions.None;
				return Regex.IsMatch(DosageXPathContext.AsString(args[0]), DosageXPathContext.AsString(args[1]), options);
			}
		}

		#endregion
	}
}
