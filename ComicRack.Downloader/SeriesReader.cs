using System.Collections.Generic;
using System.Threading;

namespace cYo.Projects.ComicRack.Downloader
{
	// Reads a series' information and chapter list with its site module, without downloading pages
	public static class SeriesReader
	{
		public class Result
		{
			public GalleryInfo Info { get; set; }

			public List<ChapterEntry> Chapters { get; set; }
		}

		public static Result Read(ModuleCatalog catalog, SiteInfo site, string url, CancellationToken cancel)
		{
			ModuleScript script = new ModuleScript(catalog, site.ModuleFile, new HttpSession())
			{
				Cancel = cancel,
				Log = _ => { },
				GetSetting = GalleryDownloader.DefaultSetting,
				// Tag and search pages queue galleries; following a series never downloads anything
				Enqueue = _ => { }
			};
			script.Register();
			script.SelectModule(UrlUtility.Host(url));
			script.Call("__reset_lists");
			script.Begin(url);
			script.CallIfDefined("GetInfo");
			GalleryInfo info = GalleryDownloader.ExportInfo(script);
			info.Url = url;
			List<ChapterEntry> chapters = script.CallIfDefined("GetChapters") ? GalleryDownloader.ExportChapters(script) : new List<ChapterEntry>();
			return new Result { Info = info, Chapters = chapters };
		}
	}
}
