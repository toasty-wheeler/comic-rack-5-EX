using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace cYo.Projects.ComicRack.Downloader
{
	public class KapowarrException : Exception
	{
		public int StatusCode { get; }

		public KapowarrException(string message, int statusCode = 0)
			: base(message)
		{
			StatusCode = statusCode;
		}
	}

	public class KapowarrVolume
	{
		[JsonProperty("id")]
		public int Id { get; set; }

		[JsonProperty("comicvine_id")]
		public int ComicVineId { get; set; }

		[JsonProperty("title")]
		public string Title { get; set; }

		[JsonProperty("year")]
		public int? Year { get; set; }

		[JsonProperty("publisher")]
		public string Publisher { get; set; }

		[JsonProperty("volume_number")]
		public int? VolumeNumber { get; set; }

		[JsonProperty("monitored")]
		public bool Monitored { get; set; }

		[JsonProperty("folder")]
		public string Folder { get; set; }

		[JsonProperty("issue_count")]
		public int IssueCount { get; set; }

		[JsonProperty("issues_downloaded")]
		public int IssuesDownloaded { get; set; }

		[JsonProperty("total_size")]
		public long? TotalSize { get; set; }
	}

	public class KapowarrSearchResult
	{
		[JsonProperty("comicvine_id")]
		public int ComicVineId { get; set; }

		[JsonProperty("title")]
		public string Title { get; set; }

		[JsonProperty("year")]
		public int? Year { get; set; }

		[JsonProperty("volume_number")]
		public int? VolumeNumber { get; set; }

		[JsonProperty("publisher")]
		public string Publisher { get; set; }

		[JsonProperty("issue_count")]
		public int IssueCount { get; set; }

		[JsonProperty("description")]
		public string Description { get; set; }

		[JsonProperty("site_url")]
		public string SiteUrl { get; set; }

		// The Kapowarr volume id when it is already in the library
		[JsonProperty("already_added")]
		public int? AlreadyAdded { get; set; }
	}

	public class KapowarrRootFolder
	{
		[JsonProperty("id")]
		public int Id { get; set; }

		[JsonProperty("folder")]
		public string Folder { get; set; }
	}

	public class KapowarrDownload
	{
		[JsonProperty("id")]
		public int Id { get; set; }

		[JsonProperty("volume_id")]
		public int? VolumeId { get; set; }

		[JsonProperty("title")]
		public string Title { get; set; }

		[JsonProperty("web_title")]
		public string WebTitle { get; set; }

		[JsonProperty("source_name")]
		public string SourceName { get; set; }

		[JsonProperty("status")]
		public string Status { get; set; }

		// 0-100
		[JsonProperty("progress")]
		public double Progress { get; set; }

		[JsonProperty("size")]
		public long Size { get; set; }

		// bytes per second
		[JsonProperty("speed")]
		public double Speed { get; set; }
	}

	// Talks to a Kapowarr server (https://github.com/Casvt/Kapowarr), the comic library manager:
	// its library, ComicVine search, adding volumes, searches for issues and the download queue.
	// Kapowarr does the downloading itself into its root folders, which ComicRack can watch.
	public class KapowarrClient : IDisposable
	{
		public const string ProjectUrl = "https://github.com/Casvt/Kapowarr";

		public const int DefaultPort = 5656;

		private readonly HttpClient http;

		public string BaseUrl { get; }

		public string ApiKey { get; set; }

		public KapowarrClient(string baseUrl, string apiKey)
		{
			BaseUrl = NormalizeBaseUrl(baseUrl);
			ApiKey = apiKey;
			ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
			http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
			http.DefaultRequestHeaders.UserAgent.ParseAdd("ComicRack-CE");
		}

		// "localhost" -> "http://localhost:5656"; keeps a sub path (Kapowarr's URL base)
		public static string NormalizeBaseUrl(string url)
		{
			string s = (url ?? string.Empty).Trim();
			if (s.Length == 0)
			{
				throw new KapowarrException("Enter the address of your Kapowarr server, for example http://localhost:5656");
			}
			if (!s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
			{
				s = "http://" + s;
			}
			if (!Uri.TryCreate(s, UriKind.Absolute, out Uri uri))
			{
				throw new KapowarrException("That is not a valid server address");
			}
			// No port given: Kapowarr's own for http, a reverse proxy's 443 for https
			bool explicitPort = System.Text.RegularExpressions.Regex.IsMatch(s, @"^https?://[^/?#]*:\d+", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
			string port = explicitPort ? ":" + uri.Port : uri.Scheme == Uri.UriSchemeHttp ? ":" + DefaultPort : string.Empty;
			string path = uri.AbsolutePath.TrimEnd('/');
			if (path.EndsWith("/api", StringComparison.OrdinalIgnoreCase))
			{
				path = path.Substring(0, path.Length - 4);
			}
			return uri.Scheme + "://" + uri.Host + port + path;
		}

		// The page of a volume in Kapowarr's web interface
		public string VolumePage(int volumeId) => BaseUrl + "/volumes/" + volumeId;

		#region Requests

		private async Task<JToken> Send(HttpMethod method, string endpoint, object body, CancellationToken cancel, bool withKey = true, string query = null)
		{
			string url = BaseUrl + "/api" + endpoint;
			List<string> parameters = new List<string>();
			if (withKey)
			{
				if (string.IsNullOrEmpty(ApiKey))
				{
					throw new KapowarrException("No API key: log in or enter Kapowarr's API key (Settings > General in Kapowarr)");
				}
				parameters.Add("api_key=" + Uri.EscapeDataString(ApiKey));
			}
			if (!string.IsNullOrEmpty(query))
			{
				parameters.Add(query);
			}
			if (parameters.Count > 0)
			{
				url += "?" + string.Join("&", parameters);
			}
			using (HttpRequestMessage request = new HttpRequestMessage(method, url))
			{
				if (body != null)
				{
					request.Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json");
				}
				HttpResponseMessage response;
				try
				{
					response = await http.SendAsync(request, cancel).ConfigureAwait(false);
				}
				catch (HttpRequestException e)
				{
					throw new KapowarrException($"Kapowarr could not be reached at {BaseUrl}: {e.GetBaseException().Message}");
				}
				catch (TaskCanceledException) when (!cancel.IsCancellationRequested)
				{
					throw new KapowarrException($"Kapowarr at {BaseUrl} did not answer in time");
				}
				using (response)
				{
					string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
					JObject json;
					try
					{
						json = JObject.Parse(text);
					}
					catch (JsonException)
					{
						throw new KapowarrException(response.IsSuccessStatusCode
							? $"{BaseUrl} doesn't look like a Kapowarr server"
							: $"Kapowarr answered HTTP {(int)response.StatusCode} {response.ReasonPhrase}", (int)response.StatusCode);
					}
					string error = json["error"]?.Type == JTokenType.String ? (string)json["error"] : null;
					if (!response.IsSuccessStatusCode || error != null)
					{
						throw new KapowarrException(Explain(error, json["result"]) ?? $"Kapowarr answered HTTP {(int)response.StatusCode} {response.ReasonPhrase}", (int)response.StatusCode);
					}
					return json["result"];
				}
			}
		}

		private static string Explain(string error, JToken result)
		{
			switch (error)
			{
				case null:
					return null;
				case "ApiKeyInvalid":
					return "Kapowarr refused the API key. Log in again or copy the key from Kapowarr (Settings > General).";
				case "PasswordInvalid":
					return "Wrong username or password";
				case "MetadataSourceRateLimitReached":
					return "ComicVine's request limit is reached; try again in a while";
				case "TaskForVolumeRunning":
					return "Kapowarr is already working on this volume";
				case "VolumeNotFound":
					return "This volume is no longer in Kapowarr's library";
				case "VolumeAlreadyAdded":
					return "This volume is already in Kapowarr's library";
				case "RootFolderNotFound":
					return "Kapowarr has no root folder yet (Kapowarr: Settings > Media Management)";
				default:
					string detail = result is JObject o && o.Count > 0 ? " " + o.ToString(Formatting.None) : string.Empty;
					return "Kapowarr: " + error + detail;
			}
		}

		private async Task<T> Get<T>(string endpoint, CancellationToken cancel, string query = null)
		{
			JToken result = await Send(HttpMethod.Get, endpoint, null, cancel, query: query).ConfigureAwait(false);
			return result == null ? default : result.ToObject<T>();
		}

		#endregion

		// 0 none, 1 password, 2 username and password
		public async Task<int> AuthenticationMethodAsync(CancellationToken cancel)
		{
			JToken r = await Send(HttpMethod.Get, "/public", null, cancel, withKey: false).ConfigureAwait(false);
			return r?["authentication_method"]?.Value<int>() ?? 0;
		}

		// Logs in (no password when Kapowarr has no login) and keeps the API key it answers with
		public async Task<string> LoginAsync(string username, string password, CancellationToken cancel)
		{
			JToken r = await Send(HttpMethod.Post, "/auth", new { username = username ?? string.Empty, password = password ?? string.Empty }, cancel, withKey: false).ConfigureAwait(false);
			ApiKey = r?["api_key"]?.ToString();
			if (string.IsNullOrEmpty(ApiKey))
			{
				throw new KapowarrException("Kapowarr sent no API key");
			}
			return ApiKey;
		}

		public Task CheckAsync(CancellationToken cancel) => Send(HttpMethod.Post, "/auth/check", new { }, cancel);

		public Task<List<KapowarrVolume>> VolumesAsync(CancellationToken cancel) => Get<List<KapowarrVolume>>("/volumes", cancel);

		public Task<List<KapowarrSearchResult>> SearchAsync(string query, CancellationToken cancel)
		{
			return Get<List<KapowarrSearchResult>>("/volumes/search", cancel, "query=" + Uri.EscapeDataString(query ?? string.Empty));
		}

		public Task<List<KapowarrRootFolder>> RootFoldersAsync(CancellationToken cancel) => Get<List<KapowarrRootFolder>>("/rootfolder", cancel);

		public Task<List<KapowarrDownload>> QueueAsync(CancellationToken cancel) => Get<List<KapowarrDownload>>("/activity/queue", cancel);

		// Adds a ComicVine volume to the library; autoSearch makes Kapowarr look for its issues right away
		public async Task<KapowarrVolume> AddVolumeAsync(int comicVineId, int rootFolderId, bool monitor, bool autoSearch, CancellationToken cancel)
		{
			JToken r = await Send(HttpMethod.Post, "/volumes", new
			{
				comicvine_id = comicVineId,
				root_folder_id = rootFolderId,
				monitor,
				monitoring_scheme = "all",
				monitor_new_issues = true,
				auto_search = autoSearch
			}, cancel).ConfigureAwait(false);
			return r?.ToObject<KapowarrVolume>();
		}

		// Starts Kapowarr's search for the volume's missing (monitored) issues
		public Task SearchVolumeAsync(int volumeId, CancellationToken cancel)
		{
			return Send(HttpMethod.Post, "/system/tasks", new { cmd = "auto_search", volume_id = volumeId }, cancel);
		}

		// Rescans the volume's folder and refreshes its ComicVine data
		public Task RefreshVolumeAsync(int volumeId, CancellationToken cancel)
		{
			return Send(HttpMethod.Post, "/system/tasks", new { cmd = "refresh_and_scan", volume_id = volumeId }, cancel);
		}

		public void Dispose()
		{
			http.Dispose();
		}
	}
}
