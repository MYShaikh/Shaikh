using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;

namespace Shaikh.Server.Controllers
{
    // Serves my Microsoft Learn badges (finished modules) and trophies (finished learning paths)
    // for the homepage, live from my public Learn profile, so a new badge shows up on its own.
    // Learn is read at most every 10 minutes and kept in memory, so visitors never wait on it.
    [ApiController]
    [Route("api/learn")]
    public class LearnController : ControllerBase
    {
        private const string UserName = "mohammadyusufishaikh-5295";
        private const string LearnSite = "https://learn.microsoft.com";
        private const string FreshKey = "learn-achievements";
        private const string LastGoodKey = "learn-achievements-last-good";

        private readonly IHttpClientFactory _httpFactory;
        private readonly IMemoryCache _cache;
        private readonly ILogger<LearnController> _log;

        public LearnController(IHttpClientFactory httpFactory, IMemoryCache cache, ILogger<LearnController> log)
        {
            _httpFactory = httpFactory;
            _cache = cache;
            _log = log;
        }

        /// <param name="Kind">"trophy" for a learning path, "badge" for a module.</param>
        public record Achievement(string Title, string Kind, string ImageUrl, string Url, DateTime GrantedOn);

        public record AchievementsResponse(string Profile, int Badges, int Trophies, List<Achievement> Items);

        [HttpGet("achievements")]
        public async Task<IActionResult> GetAchievements()
        {
            if (_cache.TryGetValue(FreshKey, out AchievementsResponse? fresh) && fresh != null)
            {
                return Ok(fresh);
            }

            try
            {
                var client = _httpFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(10);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("portfolio-site/1.0");

                // My profile name → the user id the achievements API needs
                using var profile = JsonDocument.Parse(
                    await client.GetStringAsync($"{LearnSite}/api/profiles/{UserName}"));
                string userId = profile.RootElement.GetProperty("userId").GetString()
                    ?? throw new InvalidOperationException("Learn profile has no user id.");

                using var doc = JsonDocument.Parse(
                    await client.GetStringAsync($"{LearnSite}/api/achievements/user/{userId}?locale=en-us"));

                var items = new List<Achievement>();
                foreach (var a in doc.RootElement.GetProperty("achievements").EnumerateArray())
                {
                    string category = Text(a, "category");
                    string kind = category switch
                    {
                        "learningpaths" => "trophy",
                        "modules" => "badge",
                        _ => "",
                    };
                    if (kind == "") { continue; } // only badges and trophies, like my profile's tab

                    items.Add(new Achievement(
                        Text(a, "title"),
                        kind,
                        Absolute(Text(a, "imageUrl")),
                        Absolute(Text(a, "url")),
                        a.TryGetProperty("grantedOn", out var g) && g.TryGetDateTime(out var when) ? when : DateTime.MinValue));
                }

                // Trophies first, then newest first
                items = items
                    .OrderByDescending(i => i.Kind == "trophy")
                    .ThenByDescending(i => i.GrantedOn)
                    .ToList();

                var result = new AchievementsResponse(
                    $"{LearnSite}/en-us/users/{UserName}/",
                    items.Count(i => i.Kind == "badge"),
                    items.Count(i => i.Kind == "trophy"),
                    items);

                _cache.Set(FreshKey, result, TimeSpan.FromMinutes(10));
                _cache.Set(LastGoodKey, result);
                return Ok(result);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Could not load Microsoft Learn achievements");

                if (_cache.TryGetValue(LastGoodKey, out AchievementsResponse? lastGood) && lastGood != null)
                {
                    return Ok(lastGood);
                }

                return StatusCode(503);
            }
        }

        private static string Text(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        // Learn gives site-relative paths like /training/achievements/x.svg
        private static string Absolute(string path) =>
            path.StartsWith('/') ? LearnSite + path : path;
    }
}
