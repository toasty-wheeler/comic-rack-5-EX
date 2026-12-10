using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using cYo.Projects.ComicRack.Downloader.Webcomics.Dosage;
using cYo.Projects.ComicRack.Engine;
using cYo.Projects.ComicRack.Engine.IO;

namespace cYo.Projects.ComicRack.Downloader.Webcomics
{
	// Every webcomic has a web comic file (.cbw): the recipe ComicRack reads it with plus, once
	// episodes are downloaded or read, the pages themselves (see WebComicArchive). Downloads of a
	// webcomic's episodes go into that file, whichever downloader fetches them.
	public partial class WebcomicMonitor
	{
		// "dosage:<name>" or "url:<normalized page>" -> the .cbw of a comic that isn't followed
		// (made by Browse Web Comics, Add Web Comic or a download from the Comic List)
		private readonly Dictionary<string, string> archives = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		private int archivesChecked;

		// Where new web comic files are made
		public string ArchiveFolder { get; set; }

		// The recipe for a webcomic's .cbw (false: without reading anything from the web); null
		// gives a file that only holds the pages saved in it
		public Func<Webcomic, bool, WebComic> RecipeFor { get; set; }

		// The recipe for a dosage comic that isn't followed
		public Func<DosageComic, WebComic> DosageRecipe { get; set; }

		// A new web comic file was made (to add it to the library)
		public event EventHandler<string> ArchiveCreated;

		// The .cbw a downloaded link's pages go into, or null when the link isn't a webcomic's.
		// Doesn't read the web; makes the file when needed.
		public string ArchiveFor(string url)
		{
			if (string.IsNullOrEmpty(url))
			{
				return null;
			}
			if (DosageLinks.TryParse(url, out _, out DosageComic comic, out _))
			{
				return ArchiveForDosage(comic);
			}
			Webcomic match;
			lock (Sync)
			{
				string page = DosageLinks.PageUrl(url);
				match = webcomics.FirstOrDefault(w => SameUrl(w.PageUrl, page) || (w.FeedUrl != null && SameUrl(w.FeedUrl, page))
					|| w.Entries.Any(e => e.Link != null && SameUrl(DosageLinks.PageUrl(e.Link), page)));
				if (match == null)
				{
					return archives.TryGetValue("url:" + NormalizeUrl(page), out string file) && File.Exists(file) ? file : null;
				}
			}
			return EnsureArchive(match, network: false);
		}

		// The followed comic's file, or the one made for the comic before, or a new one
		public string ArchiveForDosage(DosageComic comic, string preferredFile = null)
		{
			Webcomic followed;
			lock (Sync)
			{
				followed = webcomics.FirstOrDefault(w => string.Equals(w.DosageName, comic.Name, StringComparison.OrdinalIgnoreCase));
				if (followed == null && archives.TryGetValue("dosage:" + comic.Name, out string known) && File.Exists(known))
				{
					return known;
				}
			}
			if (followed != null)
			{
				return EnsureArchive(followed, network: false, preferredFile);
			}
			WebComic recipe = DosageRecipe?.Invoke(comic) ?? new WebComic();
			FillInfo(recipe, comic.Title, comic.Url);
			string file = CreateFile(preferredFile, comic.Title, recipe);
			lock (Sync)
			{
				archives["dosage:" + comic.Name] = file;
				Save();
			}
			return file;
		}

		// A .cbw made elsewhere (Add Web Comic): followed when ComicRack finds the comic's feed or
		// chapter list, so new episodes are saved in it. Blocks; never throws.
		public void Adopt(string file, string url, CancellationToken cancel)
		{
			lock (Sync)
			{
				Webcomic existing = webcomics.FirstOrDefault(w => SameUrl(w.PageUrl, url) || (w.FeedUrl != null && SameUrl(w.FeedUrl, url)));
				if (existing != null)
				{
					if (existing.ArchivePath == null || !File.Exists(existing.ArchivePath))
					{
						existing.ArchivePath = file;
						Save();
					}
					return;
				}
				archives["url:" + NormalizeUrl(url)] = file;
				Save();
			}
			try
			{
				Webcomic w = Discover(url, cancel);
				w.ArchivePath = file;
				AddNew(w);
			}
			catch (Exception)
			{
				// Not followed (no feed or module found); downloads of this page still go into the file
			}
		}

		// Gives the webcomic its .cbw when it has none (or the file was deleted)
		public string EnsureArchive(Webcomic webcomic, bool network, string preferredFile = null)
		{
			string current;
			lock (Sync)
			{
				current = webcomic.ArchivePath;
			}
			if (current != null && File.Exists(current))
			{
				return current;
			}
			WebComic recipe = null;
			try
			{
				recipe = RecipeFor?.Invoke(webcomic, network);
			}
			catch (Exception)
			{
			}
			recipe = recipe ?? new WebComic();
			FillInfo(recipe, webcomic.Title, webcomic.PageUrl);
			string file = CreateFile(preferredFile, webcomic.Title, recipe);
			lock (Sync)
			{
				if (webcomic.ArchivePath != null && File.Exists(webcomic.ArchivePath))
				{
					// Made by another thread meanwhile
					return webcomic.ArchivePath;
				}
				webcomic.ArchivePath = file;
				Save();
			}
			OnChanged();
			return file;
		}

		// Once per run, in the background: webcomics followed before web comic files existed get
		// theirs, and files made without a recipe (no web access then) get one when possible
		private void EnsureArchives()
		{
			if (Interlocked.Exchange(ref archivesChecked, 1) != 0 || ArchiveFolder == null)
			{
				return;
			}
			foreach (Webcomic w in Webcomics)
			{
				if (disposed.IsCancellationRequested)
				{
					return;
				}
				try
				{
					string file = EnsureArchive(w, network: true);
					WebComic recipe = WebComicArchive.LoadRecipe(file);
					if (!recipe.ImagesSpecified)
					{
						WebComic better = RecipeFor?.Invoke(w, true);
						if (better != null && better.ImagesSpecified)
						{
							better.Info = recipe.Info ?? better.Info;
							WebComicArchive.SaveRecipe(file, better);
						}
					}
				}
				catch (Exception)
				{
				}
			}
		}

		private string CreateFile(string preferredFile, string title, WebComic recipe)
		{
			string file = preferredFile;
			if (file == null)
			{
				string folder = ArchiveFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Web Comics");
				file = Path.Combine(folder, ComicPackager.SafeFileName(string.IsNullOrWhiteSpace(title) ? "Web Comic" : title.Trim()) + ".cbw");
			}
			if (File.Exists(file))
			{
				// A web comic of that name was made before (by Browse Web Comics, say): it is used
				return file;
			}
			WebComicArchive.SaveRecipe(file, recipe);
			ArchiveCreated?.Invoke(this, file);
			return file;
		}

		private static void FillInfo(WebComic recipe, string title, string url)
		{
			recipe.Info = recipe.Info ?? new ComicInfo();
			if (string.IsNullOrWhiteSpace(recipe.Info.Series))
			{
				recipe.Info.Series = title;
			}
			if (string.IsNullOrWhiteSpace(recipe.Info.Web))
			{
				recipe.Info.Web = DosageLinks.PageUrl(url);
			}
		}
	}
}
