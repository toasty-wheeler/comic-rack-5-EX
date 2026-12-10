using System;
using System.IO;
using System.Linq;
using cYo.Projects.ComicRack.Downloader.Webcomics;
using cYo.Projects.ComicRack.Downloader.Webcomics.Dosage;
using cYo.Projects.ComicRack.Engine;
using cYo.Projects.ComicRack.Engine.IO;
using cYo.Projects.ComicRack.Viewer.Views;

namespace cYo.Projects.ComicRack.Viewer
{
	// Connects followed webcomics, downloads and the library to the web comic files (.cbw) that
	// hold each webcomic's pages
	public static class WebComicArchives
	{
		private static readonly object catalogLock = new object();

		private static WebComicCatalog catalog;

		private static bool catalogFailed;

		public static string Folder
		{
			get
			{
				string folder = Program.Settings.DownloaderOutputFolder;
				return Path.Combine(string.IsNullOrEmpty(folder) ? DownloaderView.DefaultOutputFolder : folder, "Web Comics");
			}
		}

		public static void Attach(WebcomicMonitor monitor)
		{
			monitor.ArchiveFolder = Folder;
			monitor.RecipeFor = RecipeFor;
			monitor.DosageRecipe = c => CatalogRecipe(c.Name);
			monitor.ArchiveCreated += (s, file) => Program.MainForm?.BeginInvoke(new Action(() => AddToLibrary(file)));
		}

		// The rules dosage gives for the comic, as a .cbw recipe (ComicRack's web comic list)
		public static WebComic CatalogRecipe(string dosageName)
		{
			WebComicCatalog c = Catalog();
			WebComicCatalog.Entry entry = c?.Comics.FirstOrDefault(e => string.Equals(e.Name, dosageName, StringComparison.OrdinalIgnoreCase));
			return entry?.ToWebComic();
		}

		private static WebComic RecipeFor(Webcomic webcomic, bool network)
		{
			switch (webcomic.Source)
			{
				case WebcomicSource.Dosage:
					return webcomic.DosageName != null ? CatalogRecipe(webcomic.DosageName) : null;
				case WebcomicSource.Feed:
					if (!network)
					{
						return null;
					}
					// Pages listed by the feed (or followed through "next" links when the pages have them)
					WebComicDetector.Recipe recipe = new WebComicDetector().Detect(webcomic.FeedUrl ?? webcomic.PageUrl);
					return recipe?.ToWebComic();
				default:
					// Chapters of a site module or manga-downloader: the file holds the downloaded pages
					return null;
			}
		}

		private static WebComicCatalog Catalog()
		{
			lock (catalogLock)
			{
				if (catalog == null && !catalogFailed)
				{
					try
					{
						catalog = WebComicCatalog.Load();
					}
					catch (Exception)
					{
						catalogFailed = true;
					}
				}
				return catalog;
			}
		}

		// Call on the UI thread. A web comic already in the library is updated so its new pages show.
		public static void AddToLibrary(string file)
		{
			ComicBook book = Program.Database?.Books.FindItemByFile(file);
			if (book != null)
			{
				Program.QueueManager.AddBookToDynamicUpdate(book, false);
			}
			else if (Program.Settings.DownloaderAddToLibrary)
			{
				Program.Scanner.ScanFileOrFolder(file, all: true, removeMissing: false);
			}
		}

		public static bool IsWebComic(string file)
		{
			return file != null && file.EndsWith(".cbw", StringComparison.OrdinalIgnoreCase);
		}
	}
}
