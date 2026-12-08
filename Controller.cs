using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json.Linq;
using Shared;
using Shared.Attributes;
using Shared.Models.Base;
using Shared.Models.Templates;
using Shared.Services;
using Shared.Services.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web;

namespace AniLibertyFix;

public class AniLibertyFixController : BaseOnlineController
{
    static readonly HttpClient http2Client = FriendlyHttp.CreateHttp2Client();

    public AniLibertyFixController() : base(ModInit.conf)
    {
        requestInitialization += () =>
        {
            if (init.httpversion == 2)
                httpHydra.RegisterHttp(http2Client);
        };
    }

    [HttpGet, Staticache(manually: true)]
    [Route("lite/anilibertyfix")]
    async public Task<ActionResult> Index(string title, short year, string releases, bool rjson = false, bool similar = false, string source = null, string id = null, long tmdb_id = 0)
    {
        if (await IsRequestBlocked(rch: true))
            return badInitMsg;

        if (string.IsNullOrEmpty(releases) && !string.IsNullOrEmpty(source) && !string.IsNullOrEmpty(id))
        {
            if (source.Equals("aniLiberty", StringComparison.OrdinalIgnoreCase) ||
                source.Equals("aniLibertyFix", StringComparison.OrdinalIgnoreCase))
                releases = id;
        }

        if (string.IsNullOrEmpty(releases))
        {
            #region Поиск
            // id карточки TMDB: tmdb_id, а для карточек источника tmdb — id.
            long tmdbId = tmdb_id > 0 ? tmdb_id : (string.Equals(source, "tmdb", StringComparison.OrdinalIgnoreCase) && long.TryParse(id, out long idv) ? idv : 0);
            string stitle = SearchNameTo.Convert(title);
            if (stitle == null)
                return OnError();

        rhubFallback:
            var cache = await InvokeCacheResult<List<(string title, string year, int releases, string cover)>>($"anilibertyfix:search:{title}:{similar}:{tmdbId}", TimeSpan.FromHours(4), async e =>
            {
                var search = await httpHydra.Get<List<SearchItem>>($"{init.host}/api/v1/app/search/releases?query={HttpUtility.UrlEncode(title)}");

                if (search == null || search.Count == 0)
                    return e.Fail("search");

                // Франшиза тайтла по MAL ID (модуль TmdbProxyFix, tmdbfix/mal): убирает созвучные чужие аниме.
                // Нет данных, франшиза обрезана или модуля нет — фильтра нет; «похожие» (similar) не фильтруются.
                var malSet = similar || tmdbId <= 0 ? null : await GetMalFranchise(tmdbId);
                var catalog = new List<(string title, string year, int releases, string cover)>(search.Count);

                foreach (var anime in search)
                {
                    if (malSet != null && anime.mal?.id is int malId && !malSet.Contains(malId))
                        continue;

                    if (similar ||
                        SearchNameTo.StartsWith(anime.name?.main, stitle) ||
                        SearchNameTo.StartsWith(anime.name?.english, stitle) ||
                        AlternativeStartsWith(anime.name?.alternative, stitle))
                    {
                        string img = null;
                        var cover = anime.poster;
                        if (cover != null)
                            img = init.host + cover.src;

                        catalog.Add(($"{anime.name?.main} / {anime.name?.english}", anime.year.ToString(), anime.id, img));
                    }
                }

                // Фильтр по MAL убрал всё (например, у релиза AniLiberty неверный MAL ID) — повторяем без него.
                if (catalog.Count == 0 && malSet != null)
                {
                    foreach (var anime in search)
                    {
                        if (SearchNameTo.StartsWith(anime.name?.main, stitle) ||
                            SearchNameTo.StartsWith(anime.name?.english, stitle) ||
                            AlternativeStartsWith(anime.name?.alternative, stitle))
                        {
                            string img = anime.poster != null ? init.host + anime.poster.src : null;
                            catalog.Add(($"{anime.name?.main} / {anime.name?.english}", anime.year.ToString(), anime.id, img));
                        }
                    }
                }

                if (catalog.Count == 0)
                    return e.Fail("catalog");

                return e.Success(catalog);
            });

            if (IsRhubFallback(cache))
                goto rhubFallback;

            if (!similar && cache.Value != null && cache.Value.Count == 1)
                return LocalRedirect(accsArgs($"/lite/anilibertyfix?rjson={rjson}&title={HttpUtility.UrlEncode(title)}&releases={cache.Value.First().releases}"));

            return ContentTpl(cache, () =>
            {
                var stpl = new SimilarTpl(cache.Value.Count);

                foreach (var res in cache.Value)
                {
                    stpl.Append(
                        res.title,
                        res.year,
                        string.Empty,
                        $"{host}/lite/anilibertyfix?rjson={rjson}&title={HttpUtility.UrlEncode(title)}&releases={res.releases}",
                        PosterApi.Size(res.cover)
                    );
                }

                return stpl;

            });
            #endregion
        }
        else
        {
            #region Серии
        rhubFallback:
            var cache = await InvokeCacheResult<ReleaseData>($"anilibertyfix:releases2:{releases}", 20, async e =>
            {
                var root = await httpHydra.Get<Release>($"{init.host}/api/v1/anime/releases/{releases}");

                if (root?.episodes == null)
                    return e.Fail("episodes");

                int releaseId = root.id;
                if (releaseId <= 0)
                    int.TryParse(releases, out releaseId);

                return e.Success(new ReleaseData
                {
                    release = root,
                    season = await GetFranchiseSeason(releaseId, root.type?.value)
                });
            });

            if (IsRhubFallback(cache))
                goto rhubFallback;

            return ContentTpl(cache, () =>
            {
                var episodes = cache.Value.release.episodes;
                var etpl = new EpisodeTpl(episodes.Length);

                // номер сезона по франшизе; если определить не удалось - эвристика по названию/alias
                string season = cache.Value.season > 0
                    ? cache.Value.season.ToString()
                    : GetSeason(cache.Value.release);

                foreach (var episode in episodes)
                {
                    string number = episode.ordinal;

                    string name = episode.name;
                    name = string.IsNullOrEmpty(name) ? $"{number} серия" : name;

                    var streams = new StreamQualityTpl();
                    foreach (var f in new List<(string quality, string url)>
                    {
                        ("1080p", episode.hls_1080),
                        ("720p", episode.hls_720),
                        ("480p", episode.hls_480)
                    })
                    {
                        if (string.IsNullOrEmpty(f.url))
                            continue;

                        streams.Append(HostStreamProxy(f.url), f.quality);
                    }

                    SegmentTpl segments = null;

                    if (episode.opening?.start is int openingStart && episode.opening.stop is int openingStop)
                    {
                        segments ??= new SegmentTpl();
                        segments.skip(openingStart, openingStop);
                    }

                    if (episode.ending?.start is int endingStart && episode.ending.stop is int endingStop)
                    {
                        segments ??= new SegmentTpl();
                        segments.skip(endingStart, endingStop);
                    }

                    var first = streams.Firts();
                    if (first != null)
                    {
                        etpl.Append(
                            name,
                            title,
                            season,
                            number,
                            first.link,
                            streamquality: streams,
                            segments: segments
                        );
                    }
                }

                return etpl;
            });
            #endregion
        }
    }

    static bool IsMainSeries(string type)
        => string.Equals(type, "TV", StringComparison.OrdinalIgnoreCase);

    // alternative у AniLiberty - одна строка через запятую
    static bool AlternativeStartsWith(string alternative, string stitle)
    {
        if (string.IsNullOrWhiteSpace(alternative))
            return false;

        return alternative.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(a => SearchNameTo.StartsWith(a, stitle));
    }

    /// <summary>
    /// Номер сезона = позиция релиза среди TV-релизов франшизы (по sort_order).
    /// 0 - не определён (нет франшизы, не TV, ошибка запроса).
    /// </summary>
    async Task<int> GetFranchiseSeason(int releaseId, string type)
    {
        if (releaseId <= 0 || !IsMainSeries(type))
            return 0;

        try
        {
            var franchises = await httpHydra.Get<List<Franchise>>($"{init.host}/api/v1/anime/franchises/release/{releaseId}");

            var items = franchises?
                .FirstOrDefault(f => f.franchise_releases != null && f.franchise_releases.Any(r => r.release_id == releaseId))?
                .franchise_releases;

            if (items == null)
                return 0;

            int number = 0;
            foreach (var item in items.Where(r => IsMainSeries(r.release?.type?.value)).OrderBy(r => r.sort_order))
            {
                number++;
                if (item.release_id == releaseId)
                    return number;
            }
        }
        catch { }

        return 0;
    }

    // MAL ID франшизы тайтла из TmdbProxyFix (tmdbfix/mal); null — данных нет или франшиза неполная.
    static async Task<HashSet<long>> GetMalFranchise(long tmdbId)
    {
        try
        {
            var json = await Http.Get<JObject>($"http://{CoreInit.conf.listen.localhost}:{CoreInit.conf.listen.port}/tmdbfix/mal?tmdb_id={tmdbId}", timeoutSeconds: 5);
            if (json == null || json.Value<bool?>("franchise_truncated") == true)
                return null;

            var set = new HashSet<long>();
            if (json.Value<long?>("mal_id") is long malId)
                set.Add(malId);

            if (json["franchise_items"] is JArray items)
            {
                foreach (var item in items)
                    if (item.Value<long?>("mal_id") is long id)
                        set.Add(id);
            }

            return set.Count > 0 ? set : null;
        }
        catch
        {
            return null;
        }
    }

    static string GetSeason(Release release)
    {
        string alias = release.alias ?? string.Empty;
        Match match = Regex.Match(alias, @"(?:^|-)(?:season-)?([0-9]{1,2})(?:st|nd|rd|th)(?:-|$)|(?:^|-)season-([0-9]{1,2})(?:-|$)", RegexOptions.IgnoreCase);
        if (match.Success)
            return match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;

        foreach (string name in new[] { release.name?.main, release.name?.english })
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;

            match = Regex.Match(name, @"\b(?:сезон|season)\s*([0-9]{1,2})\b|\b([0-9]{1,2})\s*(?:сезон|season)\b", RegexOptions.IgnoreCase);
            if (match.Success)
                return match.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value;
        }

        // A bare number in one title can be part of the title itself. Use it only
        // when the other title confirms the same installment with a Roman numeral.
        Match numeric = Regex.Match(release.name?.main ?? string.Empty, @"\s([0-9]{1,2})(?=\s*(?::|$))");
        Match roman = Regex.Match(release.name?.english ?? string.Empty, @"\b(II|III|IV|V|VI|VII|VIII|IX|X)\b(?=\s*(?::|$))");
        if (numeric.Success && roman.Success)
        {
            string[] romans = { "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X" };
            int romanSeason = Array.IndexOf(romans, roman.Groups[1].Value) + 1;
            if (int.TryParse(numeric.Groups[1].Value, out int numericSeason) && numericSeason == romanSeason)
                return numericSeason.ToString();
        }

        return "1";
    }
}
