using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using cYo.Projects.ComicRack.Engine;
using cYo.Projects.ComicRack.Engine.IO;
using Newtonsoft.Json;

namespace cYo.Projects.ComicRack.Viewer
{
	// The web comics ComicRack knows how to read, generated from dosage's comic list
	// (tools/webcomics/export_dosage.py). Each entry becomes a .cbw web comic when it is added.
	public class WebComicCatalog
	{
		public class Rule
		{
			[JsonProperty("kind")]
			public string Kind { get; set; }

			[JsonProperty("image")]
			public List<string> Image { get; set; } = new List<string>();

			[JsonProperty("link")]
			public List<string> Link { get; set; } = new List<string>();

			[JsonProperty("multi")]
			public bool MultipleImages { get; set; }
		}

		public class Entry
		{
			[JsonProperty("name")]
			public string Name { get; set; }

			// Where reading starts: the first strip ("next") or the newest one ("prev")
			[JsonProperty("url")]
			public string Url { get; set; }

			[JsonProperty("home")]
			public string Home { get; set; }

			[JsonProperty("mode")]
			public string Mode { get; set; }

			[JsonProperty("rule")]
			public int RuleIndex { get; set; }

			[JsonProperty("lang")]
			public string Language { get; set; } = "en";

			[JsonProperty("adult")]
			public bool Adult { get; set; }

			[JsonProperty("ended")]
			public bool Ended { get; set; }

			[JsonIgnore]
			public Rule Rule { get; set; }

			// dosage names are CamelCase, sometimes with a host prefix ("ComicFury/MyComic")
			[JsonIgnore]
			public string DisplayName
			{
				get
				{
					string n = Name ?? string.Empty;
					int slash = n.LastIndexOf('/');
					string name = slash >= 0 ? n.Substring(slash + 1) : n;
					name = System.Text.RegularExpressions.Regex.Replace(name, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ").Replace('_', ' ');
					return slash >= 0 ? $"{name} ({n.Substring(0, slash)})" : name;
				}
			}

			[JsonIgnore]
			public string Site => Uri.TryCreate(Home ?? Url, UriKind.Absolute, out Uri u) ? u.Host.Replace("www.", string.Empty) : string.Empty;

			public WebComic ToWebComic()
			{
				bool xpath = string.Equals(Rule.Kind, "xpath", StringComparison.OrdinalIgnoreCase);
				WebComic.PageLink link = new WebComic.PageLink
				{
					Url = Url,
					Type = WebComic.PageLinkType.BrowseScraper
				};
				link.Parts.Add(new WebComic.PagePart
				{
					Kind = xpath ? "XPath" : null,
					Group = xpath ? 0 : 1,
					Pattern = string.Join("\n", Rule.Image),
					MaximumMatches = Rule.MultipleImages ? int.MaxValue : 1
				});
				link.Parts.Add(new WebComic.PagePart
				{
					Kind = xpath ? "XPath" : null,
					Group = xpath ? 0 : 1,
					Pattern = string.Join("\n", Rule.Link),
					MaximumMatches = 1,
					Previous = Mode == "prev"
				});
				WebComic comic = new WebComic
				{
					Info = new ComicInfo
					{
						Series = DisplayName,
						Web = Home ?? Url,
						LanguageISO = Language ?? "en",
						Notes = "Web comic from ComicRack's catalogue (rules from dosage, MIT licence)"
					}
				};
				if (Adult)
				{
					comic.Info.AgeRating = "Adults Only 18+";
				}
				comic.Images.Add(link);
				return comic;
			}

			public string FileName => string.Concat(DisplayName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim(' ', '.') + ".cbw";
		}

		[JsonProperty("source")]
		public string Source { get; set; }

		[JsonProperty("licence")]
		public string Licence { get; set; }

		[JsonProperty("rules")]
		public List<Rule> Rules { get; set; } = new List<Rule>();

		[JsonProperty("comics")]
		public List<Entry> Comics { get; set; } = new List<Entry>();

		public static string DefaultFile => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "WebComics.json");

		public static WebComicCatalog Load(string file = null)
		{
			WebComicCatalog catalog = JsonConvert.DeserializeObject<WebComicCatalog>(File.ReadAllText(file ?? DefaultFile));
			foreach (Entry e in catalog.Comics)
			{
				e.Rule = e.RuleIndex >= 0 && e.RuleIndex < catalog.Rules.Count ? catalog.Rules[e.RuleIndex] : null;
			}
			catalog.Comics.RemoveAll(e => e.Rule == null || string.IsNullOrEmpty(e.Url));
			return catalog;
		}
	}
}
