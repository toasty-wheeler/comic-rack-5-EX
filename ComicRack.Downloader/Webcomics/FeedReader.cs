using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace cYo.Projects.ComicRack.Downloader.Webcomics
{
	public class FeedItem
	{
		public string Id { get; set; }

		public string Title { get; set; }

		public string Link { get; set; }

		public DateTime? Published { get; set; }
	}

	public class Feed
	{
		public string Title { get; set; }

		public string Link { get; set; }

		public List<FeedItem> Items { get; } = new List<FeedItem>();
	}

	// Reads RSS 2.0, RSS 1.0 (RDF) and Atom feeds
	public static class FeedReader
	{
		public static bool LooksLikeFeed(string text)
		{
			if (string.IsNullOrEmpty(text))
			{
				return false;
			}
			string head = text.TrimStart('﻿', ' ', '\t', '\r', '\n');
			head = head.Substring(0, Math.Min(head.Length, 1000));
			return head.StartsWith("<", StringComparison.Ordinal)
				&& (head.IndexOf("<rss", StringComparison.OrdinalIgnoreCase) >= 0
					|| head.IndexOf("<feed", StringComparison.OrdinalIgnoreCase) >= 0
					|| head.IndexOf("<rdf:RDF", StringComparison.OrdinalIgnoreCase) >= 0);
		}

		public static Feed Parse(string text, string baseUrl)
		{
			XDocument doc;
			XmlReaderSettings settings = new XmlReaderSettings
			{
				DtdProcessing = DtdProcessing.Ignore,
				XmlResolver = null,
				CheckCharacters = false
			};
			using (XmlReader reader = XmlReader.Create(new StringReader(text.TrimStart('﻿', ' ', '\t', '\r', '\n')), settings))
			{
				doc = XDocument.Load(reader);
			}
			XElement root = doc.Root ?? throw new InvalidDataException("Empty feed");
			Feed feed = new Feed();
			switch (root.Name.LocalName)
			{
				case "rss":
				{
					XElement channel = Child(root, "channel") ?? root;
					feed.Title = Text(Child(channel, "title"));
					feed.Link = Text(Child(channel, "link"));
					foreach (XElement item in Children(channel, "item"))
					{
						feed.Items.Add(new FeedItem
						{
							Title = Text(Child(item, "title")),
							Link = Text(Child(item, "link")),
							Id = Text(Child(item, "guid")),
							Published = ParseDate(Text(Child(item, "pubDate")) ?? Text(Child(item, "date")))
						});
					}
					break;
				}
				case "RDF":
				{
					XElement channel = Child(root, "channel");
					feed.Title = Text(Child(channel, "title"));
					feed.Link = Text(Child(channel, "link"));
					foreach (XElement item in Children(root, "item"))
					{
						feed.Items.Add(new FeedItem
						{
							Title = Text(Child(item, "title")),
							Link = Text(Child(item, "link")),
							Id = (string)item.Attributes().FirstOrDefault(a => a.Name.LocalName == "about"),
							Published = ParseDate(Text(Child(item, "date")))
						});
					}
					break;
				}
				case "feed":
				{
					feed.Title = Text(Child(root, "title"));
					feed.Link = AtomLink(root);
					foreach (XElement entry in Children(root, "entry"))
					{
						feed.Items.Add(new FeedItem
						{
							Title = Text(Child(entry, "title")),
							Link = AtomLink(entry),
							Id = Text(Child(entry, "id")),
							Published = ParseDate(Text(Child(entry, "published")) ?? Text(Child(entry, "updated")))
						});
					}
					break;
				}
				default:
					throw new InvalidDataException("Not an RSS or Atom feed");
			}
			foreach (FeedItem item in feed.Items)
			{
				if (!string.IsNullOrEmpty(item.Link))
				{
					item.Link = UrlUtility.Resolve(item.Link, baseUrl);
				}
				item.Title = string.IsNullOrWhiteSpace(item.Title) ? item.Link : CleanText(item.Title);
				if (string.IsNullOrWhiteSpace(item.Id))
				{
					item.Id = !string.IsNullOrEmpty(item.Link) ? item.Link : item.Title;
				}
			}
			feed.Items.RemoveAll(i => string.IsNullOrEmpty(i.Id));
			feed.Title = CleanText(feed.Title);
			if (!string.IsNullOrEmpty(feed.Link))
			{
				feed.Link = UrlUtility.Resolve(feed.Link, baseUrl);
			}
			return feed;
		}

		private static XElement Child(XElement e, string name)
		{
			return e?.Elements().FirstOrDefault(c => c.Name.LocalName == name);
		}

		private static IEnumerable<XElement> Children(XElement e, string name)
		{
			return e?.Elements().Where(c => c.Name.LocalName == name) ?? Enumerable.Empty<XElement>();
		}

		private static string Text(XElement e)
		{
			string s = e?.Value.Trim();
			return string.IsNullOrEmpty(s) ? null : s;
		}

		private static string AtomLink(XElement e)
		{
			List<XElement> links = Children(e, "link").ToList();
			XElement link = links.FirstOrDefault(l => (string)l.Attribute("rel") == "alternate")
				?? links.FirstOrDefault(l => l.Attribute("rel") == null)
				?? links.FirstOrDefault();
			return (string)link?.Attribute("href");
		}

		private static string CleanText(string s)
		{
			if (s == null)
			{
				return null;
			}
			s = Regex.Replace(s, "<[^>]+>", string.Empty);
			s = System.Net.WebUtility.HtmlDecode(s);
			return Regex.Replace(s, @"\s+", " ").Trim();
		}

		private static readonly Dictionary<string, string> zones = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
		{
			["UT"] = "+00:00", ["UTC"] = "+00:00", ["GMT"] = "+00:00", ["Z"] = "+00:00",
			["EST"] = "-05:00", ["EDT"] = "-04:00", ["CST"] = "-06:00", ["CDT"] = "-05:00",
			["MST"] = "-07:00", ["MDT"] = "-06:00", ["PST"] = "-08:00", ["PDT"] = "-07:00",
			["KST"] = "+09:00", ["JST"] = "+09:00"
		};

		// RFC 822 (RSS) and ISO 8601 (Atom) dates, as UTC
		public static DateTime? ParseDate(string s)
		{
			if (string.IsNullOrWhiteSpace(s))
			{
				return null;
			}
			s = s.Trim();
			if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset dto))
			{
				return dto.UtcDateTime;
			}
			// "Mon, 24 Feb 2025 02:01:48 GMT" / "+0000": drop the weekday, make the zone parseable
			string t = Regex.Replace(s, @"^[A-Za-z]{3,},\s*", string.Empty);
			t = Regex.Replace(t, @"\s([A-Za-z]{1,4})$", m => zones.TryGetValue(m.Groups[1].Value, out string z) ? " " + z : string.Empty);
			t = Regex.Replace(t, @"([+-]\d{2})(\d{2})$", "$1:$2");
			string[] formats = { "d MMM yyyy HH:mm:ss zzz", "d MMM yyyy HH:mm zzz", "d MMM yyyy HH:mm:ss", "d MMM yyyy" };
			if (DateTimeOffset.TryParseExact(t, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces, out dto))
			{
				return dto.UtcDateTime;
			}
			return null;
		}
	}
}
