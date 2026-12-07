using System;

namespace cYo.Projects.ComicRack.Downloader.Webcomics.Dosage
{
	// Download links for dosage comics: a strip page plus the comic's name in the fragment, so the
	// link still opens the strip in a browser
	public static class DosageLinks
	{
		// <strip page>#dosage=<name>: that strip
		public const string StripFragment = "#dosage=";

		// <comic url>#dosage-archive=<name>: every strip, newest to first
		public const string ArchiveFragment = "#dosage-archive=";

		public static string StripLink(DosageComic comic, string pageUrl)
		{
			return WithoutFragment(pageUrl) + StripFragment + Uri.EscapeDataString(comic.Name);
		}

		public static string ArchiveLink(DosageComic comic)
		{
			return WithoutFragment(comic.Url) + ArchiveFragment + Uri.EscapeDataString(comic.Name);
		}

		public static bool IsDosageLink(string link)
		{
			return link != null && (link.Contains(StripFragment) || link.Contains(ArchiveFragment));
		}

		// Splits a dosage link; false when it isn't one or the comic is unknown
		public static bool TryParse(string link, out string pageUrl, out DosageComic comic, out bool archive)
		{
			pageUrl = null;
			comic = null;
			archive = false;
			if (link == null)
			{
				return false;
			}
			int i = link.IndexOf(ArchiveFragment, StringComparison.Ordinal);
			int length = ArchiveFragment.Length;
			archive = i >= 0;
			if (i < 0)
			{
				i = link.IndexOf(StripFragment, StringComparison.Ordinal);
				length = StripFragment.Length;
			}
			if (i < 0)
			{
				return false;
			}
			pageUrl = link.Substring(0, i);
			comic = DosageCatalog.Find(Uri.UnescapeDataString(link.Substring(i + length)));
			return comic != null;
		}

		// The page a link opens in a browser (dosage's part removed)
		public static string PageUrl(string link)
		{
			int i = link?.IndexOf("#dosage", StringComparison.Ordinal) ?? -1;
			return i < 0 ? link : link.Substring(0, i);
		}

		private static string WithoutFragment(string url)
		{
			int hash = (url ?? string.Empty).IndexOf('#');
			return hash < 0 ? url : url.Substring(0, hash);
		}
	}
}
