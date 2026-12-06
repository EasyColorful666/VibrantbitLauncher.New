using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using VibrantbitLauncher.Helpers;

namespace VibrantbitLauncher.Services
{
    /// <summary>
    /// CurseForge 官方 Core API 客户端。
    ///
    /// <para>
    /// 和 Modrinth 那条线（<see cref="ModrinthSearchService"/>）的区别在于**必须带密钥**：
    /// 请求头 <c>x-api-key</c>，密钥由用户自己在 <c>console.curseforge.com</c> 申请，
    /// 存在本地设置里，不进仓库、不进备份。
    /// </para>
    ///
    /// <para>
    /// 不把密钥写死进程序是硬要求：CurseForge 的 API 条款禁止公开和转授密钥，
    /// 而本项目是 AGPL 开源的 —— 一旦编进二进制，源码一发布密钥就等于公开，
    /// 很快会被吊销，连带整个项目被拉黑。所以只能「用户填自己的」。
    /// </para>
    ///
    /// <para>
    /// 接口文档：https://docs.curseforge.com/rest-api/
    /// </para>
    /// </summary>
    public static class CurseForgeApi
    {
        // ==================== 常量 ====================

        /// <summary>Minecraft 在 CurseForge 的 gameId，所有接口都要带。</summary>
        public const int GameIdMinecraft = 432;

        /// <summary>分区（class）编号。这几个是 CurseForge 站上的固定值，不是我们编的。</summary>
        public const int ClassMods = 6;
        public const int ClassResourcePacks = 12;
        public const int ClassWorlds = 17;
        public const int ClassModpacks = 4471;
        public const int ClassShaders = 6552;

        /// <summary>单页上限。CurseForge 硬性限制 50，超过会被截断。</summary>
        public const int MaxPageSize = 50;

        /// <summary>
        /// 本工程里代表「这条资源来自 CurseForge」的标记。
        /// 搜索结果卡片、详情页都靠它分派到另一套接口，所以放在客户端这边统一给。
        /// </summary>
        public const string SourceTag = "CurseForge";

        /// <summary>搜索结果最多翻到第几页（index + pageSize 不得超过 10000，50 × 200 = 10000）。</summary>
        public const int MaxPageIndex = 200;

        private const string BaseUrl = "https://api.curseforge.com/v1";

        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(25);

        /// <summary>429 / 5xx 的重试次数。</summary>
        private const int MaxAttempts = 3;

        /// <summary>403 的重试次数 —— 边缘丢请求头是概率事件，多试几次基本都能过。</summary>
        private const int MaxAuthAttempts = 5;

        /// <summary>
        /// 搜索路径。同样一条接口，<c>/mods/search</c> 和 <c>/mods/search/</c> 在 CurseForge 的
        /// 边缘上是两套配置，出问题时都回 403。主路用不带斜杠的（实测分区、关键词、排序过滤都正常），
        /// 被 403 才翻面（见 <c>SearchPageAsync</c>）。
        /// </summary>
        private static string _searchPath = "/mods/search";

        private static readonly HttpClient Http = CreateClient();

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        /// <summary>
        /// 分类缓存：classId → 分类表。
        /// 分类一年也不变一次，一次运行里拉一遍就够；失败不写缓存，下次还会重试。
        /// </summary>
        private static readonly Dictionary<int, List<CfCategory>> CategoryCache = new();

        private static readonly object CategoryLock = new();

        // ==================== 配置 ====================

        /// <summary>
        /// 内置密钥的来源。
        ///
        /// <para>
        /// 构建时由 <c>-p:CurseForgeApiKey=...</c> 注入成程序集元数据
        /// （见 csproj 里的 <c>AssemblyMetadataAttribute</c>），运行期反射读出来。
        /// **不写进源码**：仓库是公开的，源码里出现密钥就等于公开密钥，
        /// 会被 CurseForge 吊销，也会让整个项目被拉黑。
        /// </para>
        ///
        /// <para>发布流程在 GitHub Actions 里从 secret 传进来，本地构建则用命令行参数。</para>
        /// </summary>
        private static readonly Lazy<string> EmbeddedKey = new(ReadEmbeddedKey);

        private static string ReadEmbeddedKey()
        {
            foreach (var attribute in typeof(CurseForgeApi).Assembly
                         .GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>())
            {
                if (attribute.Key == "CurseForgeApiKey" && !string.IsNullOrWhiteSpace(attribute.Value))
                    return attribute.Value.Trim();
            }

            return string.Empty;
        }
        /// <summary>
        /// 当前可用的密钥。
        ///
        /// <para>
        /// 优先级：<c>VBL_CF_KEY</c> 环境变量 → 构建时注入的内置密钥。
        /// 留环境变量这条是为了排查问题（换一个密钥试试、或临时用自己的额度），
        /// 不用为了试一次就重新编译。
        /// </para>
        /// </summary>
        public static string ApiKey
        {
            get
            {
                var fromEnvironment = Environment.GetEnvironmentVariable("VBL_CF_KEY");
                if (!string.IsNullOrWhiteSpace(fromEnvironment))
                    return fromEnvironment.Trim();

                return EmbeddedKey.Value;
            }
        }

        /// <summary>有没有密钥。没有就不发请求，直接给用户一句可读的说明。</summary>
        public static bool IsConfigured => ApiKey.Length > 0;

        // ==================== HTTP ====================

        /// <summary>
        /// 建 HttpClient。代理逻辑与 Modrinth 那套保持一致 ——
        /// 国内访问 api.curseforge.com 同样经常要挂代理，
        /// 而 HttpClient 默认只认系统代理，读不到 HTTP_PROXY/HTTPS_PROXY 环境变量。
        /// </summary>
        private static HttpClient CreateClient()
        {
            var handler = new SocketsHttpHandler
            {
                ConnectTimeout = TimeSpan.FromSeconds(10),
                UseProxy = true,
                Proxy = BuildProxy(),
                PooledConnectionLifetime = TimeSpan.FromMinutes(3),
                MaxConnectionsPerServer = 8,
                AutomaticDecompression = DecompressionMethods.All,
            };

            var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            try
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("VibrantbitLauncher/1.0");
                client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            }
            catch
            {
                // UserAgent 解析失败不影响功能，最多被 CDN 当成匿名请求
            }

            return client;
        }

        private static IWebProxy? BuildProxy()
        {
            foreach (var key in new[] { "HTTPS_PROXY", "https_proxy", "HTTP_PROXY", "http_proxy" })
            {
                var raw = Environment.GetEnvironmentVariable(key);
                if (string.IsNullOrWhiteSpace(raw))
                    continue;
                if (Uri.TryCreate(raw, UriKind.Absolute, out var uri))
                    return new WebProxy(uri);
            }

            return WebRequest.DefaultWebProxy;
        }

        /// <summary>
        /// 发一个 GET 并反序列化。所有接口共用。
        ///
        /// <para>
        /// 重试策略按状态码分：429（限流）读 <c>Retry-After</c> 等够了再来；
        /// 5xx 按次数退避；4xx（除 429）是请求本身的问题，重试只会白烧配额。
        /// </para>
        /// </summary>
        private static async Task<T> GetAsync<T>(string url, CancellationToken cancellationToken)
        {
            var key = ApiKey;
            if (key.Length == 0)
                throw new CurseForgeException(
                    "这个版本没有内置 CurseForge 密钥，所以取不到 CurseForge 的数据。"
                    + "换用带密钥的正式发布包，或设置环境变量 VBL_CF_KEY 后再试。",
                    null);

            Exception? last = null;

            for (var attempt = 1; attempt <= MaxAuthAttempts; attempt++)
            {
                if (attempt > 1)
                {
                    try { await Task.Delay(300 * attempt, cancellationToken).ConfigureAwait(false); }
                    catch (OperationCanceledException) { throw; }
                }

                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    cts.CancelAfter(RequestTimeout);

                    using var request = new HttpRequestMessage(HttpMethod.Get, url);

                    // 头名必须写成 X-Api-Key。文档写的是 x-api-key，但边缘对大小写敏感：
                    // 用全小写时有一部分请求会被判成「没带密钥」直接 403。
                    request.Headers.TryAddWithoutValidation("X-Api-Key", key);

                    using var resp = await Http
                        .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                        .ConfigureAwait(false);

                    if (!resp.IsSuccessStatusCode)
                    {
                        var status = resp.StatusCode;

                        // 403 基本都不是密钥的问题：CurseForge 的边缘会间歇性地把 X-Api-Key 丢掉，
                        // 原样回一句「Forbidden: API Key missing or invalid」，而且这条错误还会被边缘缓存住。
                        // 实测同一条 URL 连打十次能全过，所以 403 必须重试，不能像以前那样一次就判死。
                        if (status == HttpStatusCode.Forbidden)
                        {
                            Serilog.Log.Warning(
                                "CurseForge 返回 403（第 {Attempt}/{Max} 次），多半是边缘把密钥头丢了：{Url}",
                                attempt, MaxAuthAttempts, url);

                            last = new CurseForgeException(
                                "CurseForge 一直返回 403（没认出密钥）。这通常是它接口边缘在丢请求头，"
                                + "过一会儿再试一般就好；如果一直这样，到 console.curseforge.com "
                                + "确认密钥仍然有效、且已经同意 API 条款。",
                                null)
                            { IsMissingKey = true };

                            if (attempt < MaxAuthAttempts)
                                continue;

                            throw last;
                        }

                        if (status == HttpStatusCode.NotFound)
                            throw new CurseForgeException(
                                "CurseForge 上没有这个项目（404），可能已被作者删除或转为私有。",
                                null);

                        if (status == HttpStatusCode.TooManyRequests)
                        {
                            // 免费额度约 1000 次/小时，装大整合包时很容易撞上
                            var wait = RetryAfter(resp) ?? TimeSpan.FromSeconds(5);
                            Serilog.Log.Warning(
                                "CurseForge 限流（第 {Attempt}/{Max} 次），等 {Wait} 秒后重试：{Url}",
                                attempt, MaxAttempts, (int)wait.TotalSeconds, url);

                            last = new CurseForgeException(
                                "CurseForge 请求频率超限（429）。免费密钥每小时约 1000 次，"
                                + "请等几分钟再试，或把「同时下载文件数」调小一点。",
                                null);

                            if (attempt < MaxAttempts)
                            {
                                try { await Task.Delay(wait, cancellationToken).ConfigureAwait(false); }
                                catch (OperationCanceledException) { throw; }
                                continue;
                            }

                            throw last;
                        }

                        throw new HttpRequestException(
                            $"HTTP {(int)status} {status}", inner: null, statusCode: status);
                    }

                    var json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                    var parsed = JsonSerializer.Deserialize<T>(json, JsonOptions);
                    if (parsed is null)
                        throw new CurseForgeException("CurseForge 返回了空响应，请稍后重试。", null);

                    return parsed;
                }
                catch (Exception ex) when (
                    ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    // 已经翻成中文的、明确不可重试的错误，原样抛出去
                    if (ex is CurseForgeException)
                        throw;

                    last = ex;

                    // 4xx（429 已在上面单独处理）不再重试
                    if (ex is HttpRequestException { StatusCode: not null } h
                        && (int)h.StatusCode.Value is >= 400 and < 500 and not 429)
                    {
                        break;
                    }

                    Serilog.Log.Warning(
                        ex, "CurseForge 请求失败（第 {Attempt}/{Max} 次）：{Url}", attempt, MaxAttempts, url);
                }
            }

            throw new CurseForgeException(DescribeError(last), last);
        }

        /// <summary>读 <c>Retry-After</c>（秒数或 HTTP 日期两种写法），最多等 30 秒。</summary>
        private static TimeSpan? RetryAfter(HttpResponseMessage resp)
        {
            var header = resp.Headers.RetryAfter;
            if (header is null)
                return null;

            var wait = header.Delta
                       ?? (header.Date is { } date ? date - DateTimeOffset.UtcNow : null);

            if (wait is not { } span || span <= TimeSpan.Zero)
                return null;

            return span > TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : span;
        }

        /// <summary>把网络异常翻成一句用户能照着做的话。</summary>
        public static string DescribeError(Exception? ex)
        {
            if (ex is null)
                return "未知错误";

            if (ex is CurseForgeException)
                return ex.Message;

            if (ex is OperationCanceledException or TimeoutException || ex.InnerException is TimeoutException)
                return "连接 CurseForge 超时。它的服务器在境外，国内网络通常需要开启代理后重试。";

            if (ex is HttpRequestException httpEx)
            {
                if (httpEx.StatusCode.HasValue)
                {
                    var code = (int)httpEx.StatusCode.Value;
                    return code switch
                    {
                        >= 500 => $"CurseForge 服务器返回 {code}（服务端故障，稍后重试）",
                        _ => $"CurseForge 返回 {code}",
                    };
                }

                return "无法连接 CurseForge。请检查网络或代理设置后重试。";
            }

            if (ex is JsonException)
                return "CurseForge 返回的数据不完整（响应被中途截断），通常是网络不稳，请重试。";

            return ex.Message;
        }

        // ==================== 搜索 ====================

        /// <summary>
        /// 搜索某一类资源。
        ///
        /// <paramref name="sortField"/> 用 CurseForge 的枚举：
        /// 1 特色 / 2 热度 / 3 最近更新 / 6 总下载量。
        /// 带关键词搜索时官方站自己用的是 1，不带关键词时是 2，这里照抄。
        /// </summary>
        public static async Task<CfSearchPage> SearchAsync(
            int classId,
            string? query = null,
            string? gameVersion = null,
            ModLoaderKind? loader = null,
            long? categoryId = null,
            int sortField = 0,
            int pageIndex = 0,
            int pageSize = 20,
            CancellationToken cancellationToken = default)
        {
            pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
            pageIndex = Math.Clamp(pageIndex, 0, MaxPageIndex);

            var effectiveSort = sortField > 0 ? sortField : string.IsNullOrWhiteSpace(query) ? 2 : 1;

            // 取一页。offset 按用户要的那一页算，size 可以换。
            async Task<CfSearchPage> FetchAsync(int size)
            {
                var q = new List<string>
                {
                    $"gameId={GameIdMinecraft}",
                    $"classId={classId}",
                    $"index={pageIndex * pageSize}",
                    $"pageSize={size}",
                };

                if (!string.IsNullOrWhiteSpace(query))
                    q.Add("searchFilter=" + Uri.EscapeDataString(query.Trim()));

                if (!string.IsNullOrWhiteSpace(gameVersion) && gameVersion != "任意" && gameVersion != "全部")
                    q.Add("gameVersion=" + Uri.EscapeDataString(gameVersion));

                // 官方文档写明 modLoaderType 必须与 gameVersion 搭配，单独发会被忽略甚至报错
                if (loader is { } kind && kind != ModLoaderKind.Vanilla && kind != ModLoaderKind.Unknown
                    && !string.IsNullOrWhiteSpace(gameVersion) && gameVersion != "任意" && gameVersion != "全部")
                {
                    q.Add("modLoaderType=" + (int)ToCurseLoader(kind));
                }

                if (categoryId is > 0)
                    q.Add("categoryId=" + categoryId.Value);

                q.Add("sortField=" + effectiveSort);
                q.Add("sortOrder=desc");

                var page = await SearchPageAsync("/mods/search", q, cancellationToken).ConfigureAwait(false);
                return new CfSearchPage
                {
                    Mods = page.Data ?? new List<CfMod>(),
                    TotalCount = page.Pagination?.TotalCount ?? 0
                };
            }

            var result = await FetchAsync(pageSize).ConfigureAwait(false);
            var mods = classId > 0 ? KeepClass(result.Mods, classId) : result.Mods;

            // 兜底：边缘偶尔会把别的分区的内容当成这一页塞回来（分区参数被吞掉）。
            // 只留分区对得上的，一条都不剩就换个 pageSize 再要一次 —— 那是另一块缓存，通常就对了。
            if (classId > 0 && mods.Count == 0 && result.Mods.Count > 0 && pageSize < MaxPageSize)
            {
                var retry = await FetchAsync(pageSize + 1).ConfigureAwait(false);
                var retryMods = KeepClass(retry.Mods, classId);
                if (retryMods.Count > 0)
                {
                    result = retry;
                    mods = retryMods;
                }
                else
                {
                    Serilog.Log.Information(
                        "CurseForge 这一页（第 {Index} 条起）拿回来的都是别的分区，要的是 {Want}",
                        pageIndex * pageSize, classId);
                }
            }

            return new CfSearchPage { Mods = mods, TotalCount = result.TotalCount };
        }

        /// <summary>只留属于 <paramref name="classId"/> 的条目（ClassId 缺失的老数据放行）。</summary>
        private static List<CfMod> KeepClass(List<CfMod> mods, int classId)
        {
            var kept = new List<CfMod>(mods.Count);
            foreach (var mod in mods)
            {
                if (mod.ClassId == 0 || mod.ClassId == classId)
                    kept.Add(mod);
            }
            return kept;
        }

        /// <summary>
        /// 打搜索接口，带一次路径翻面。
        ///
        /// <c>/mods/search</c> 和 <c>/mods/search/</c> 在 CurseForge 的边缘上是两套配置，
        /// 出问题的表现都是「403 + Forbidden: API Key missing or invalid」，跟密钥本身无关。
        /// 主路走不带斜杠的（实测参数过滤都正常），真被 403 了再翻面试一次，成了就记住。
        /// </summary>
        private static async Task<CfListResponse<CfMod>> SearchPageAsync(
            string basePath, List<string> query, CancellationToken cancellationToken)
        {
            var path = _searchPath;
            var url = $"{BaseUrl}{path}?" + string.Join("&", query);

            try
            {
                return await GetAsync<CfListResponse<CfMod>>(url, cancellationToken).ConfigureAwait(false);
            }
            catch (CurseForgeException ex) when (ex.IsMissingKey)
            {
                var flipped = path.EndsWith('/') ? basePath : basePath + "/";
                if (flipped == path)
                    throw;

                var retryUrl = $"{BaseUrl}{flipped}?" + string.Join("&", query);
                var page = await GetAsync<CfListResponse<CfMod>>(retryUrl, cancellationToken).ConfigureAwait(false);
                _searchPath = flipped;
                return page;
            }
        }

        // ==================== 文件 ====================

        /// <summary>
        /// 拉一个项目下的文件。
        /// CurseForge 的文件接口按发布时间倒序返回，翻到 <paramref name="maxPages"/> 页为止。
        /// 老模组的文件可能上百个，全拉没意义 —— 用户要的一般是最近的。
        /// </summary>
        public static async Task<List<CfFile>> GetFilesAsync(
            int modId,
            string? gameVersion = null,
            ModLoaderKind? loader = null,
            int maxPages = 3,
            CancellationToken cancellationToken = default)
        {
            var all = new List<CfFile>();

            for (var page = 0; page < Math.Max(1, maxPages); page++)
            {
                var q = new List<string>
                {
                    $"index={page * MaxPageSize}",
                    $"pageSize={MaxPageSize}",
                };

                if (!string.IsNullOrWhiteSpace(gameVersion) && gameVersion != "任意" && gameVersion != "全部")
                    q.Add("gameVersion=" + Uri.EscapeDataString(gameVersion));

                if (loader is { } kind && kind != ModLoaderKind.Vanilla && kind != ModLoaderKind.Unknown
                    && !string.IsNullOrWhiteSpace(gameVersion) && gameVersion != "任意" && gameVersion != "全部")
                {
                    q.Add("modLoaderType=" + (int)ToCurseLoader(kind));
                }

                var url = $"{BaseUrl}/mods/{modId}/files?" + string.Join("&", q);
                var response = await GetAsync<CfListResponse<CfFile>>(url, cancellationToken).ConfigureAwait(false);

                var batch = response.Data ?? new List<CfFile>();
                all.AddRange(batch);

                if (batch.Count < MaxPageSize)
                    break;
            }

            return all;
        }

        /// <summary>
        /// 取单个文件。返回的数据里有文件名、大小、SHA1 和下载地址 ——
        /// 下载整合包里的模组时，一次调用就能把要的东西拿全。
        /// </summary>
        public static async Task<CfFile?> GetFileAsync(
            int modId, int fileId, CancellationToken cancellationToken = default)
        {
            var url = $"{BaseUrl}/mods/{modId}/files/{fileId}";
            var response = await GetAsync<CfDataResponse<CfFile>>(url, cancellationToken).ConfigureAwait(false);
            return response.Data;
        }

        /// <summary>
        /// 取下载地址。
        ///
        /// <para>
        /// 返回 null 表示**作者关掉了第三方分发**（项目设置里那个开关）。
        /// 这不是我们的 bug，也没有绕过的办法，只能提示用户去网页手动下载。
        /// </para>
        /// </summary>
        public static async Task<string?> GetDownloadUrlAsync(
            int modId, int fileId, CancellationToken cancellationToken = default)
        {
            var url = $"{BaseUrl}/mods/{modId}/files/{fileId}/download-url";

            try
            {
                var response = await GetAsync<CfDataResponse<string>>(url, cancellationToken).ConfigureAwait(false);
                var value = response.Data;
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
            catch (CurseForgeException ex) when (ex.Message.Contains("404", StringComparison.Ordinal))
            {
                // 文件被删了：当作「没有地址」处理，让上层给出手动清单
                return null;
            }
        }

        // ==================== 分类 ====================

        /// <summary>
        /// 拉某一类的分类表（用于「标签」下拉）。
        /// 拉过一次就缓存：这些分类是站上人工维护的，一次运行里不会变。
        /// </summary>
        public static async Task<List<CfCategory>> GetCategoriesAsync(
            int classId, CancellationToken cancellationToken = default)
        {
            lock (CategoryLock)
            {
                if (CategoryCache.TryGetValue(classId, out var cached))
                    return cached;
            }

            var url = $"{BaseUrl}/categories?gameId={GameIdMinecraft}&classId={classId}";
            var response = await GetAsync<CfListResponse<CfCategory>>(url, cancellationToken).ConfigureAwait(false);

            // isClass 为 true 的是「分区」本身（如 Mods / Modpacks），不是可筛选的标签
            var list = (response.Data ?? new List<CfCategory>())
                .Where(c => !c.IsClass)
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            lock (CategoryLock)
            {
                CategoryCache[classId] = list;
            }

            return list;
        }

        /// <summary>按分类名找 id（标签下拉存的是名字，接口要的是数字）。</summary>
        public static long? FindCategoryId(int classId, string? name)
        {
            if (string.IsNullOrWhiteSpace(name) || name == "全部")
                return null;

            lock (CategoryLock)
            {
                if (!CategoryCache.TryGetValue(classId, out var list))
                    return null;

                return list.FirstOrDefault(c =>
                    string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))?.Id;
            }
        }

        /// <summary>把分类表灌进缓存（页面拉到之后调一次，FindCategoryId 才有东西可查）。</summary>
        public static void PrimeCategories(int classId, List<CfCategory> categories)
        {
            lock (CategoryLock)
            {
                CategoryCache[classId] = categories;
            }
        }

        // ==================== 连通性 ====================

        /// <summary>
        /// 验证密钥能不能用。正常返回 null，有问题返回一句中文说明。
        /// 打的是最小的那个接口（games），不消耗搜索配额。
        /// </summary>
        public static async Task<string?> TestAsync(CancellationToken cancellationToken = default)
        {
            if (!IsConfigured)
                return "还没填密钥";

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(20));

                using var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/games");
                request.Headers.TryAddWithoutValidation("x-api-key", ApiKey);

                using var resp = await Http.SendAsync(request, cts.Token).ConfigureAwait(false);

                if (resp.IsSuccessStatusCode)
                    return null;

                return resp.StatusCode switch
                {
                    HttpStatusCode.Forbidden => "密钥无效（403），重新生成一个",
                    HttpStatusCode.Unauthorized => "密钥无效（401），重新生成一个",
                    HttpStatusCode.TooManyRequests => "请求超限（429），过几分钟再试",
                    _ => $"CurseForge 返回 {(int)resp.StatusCode}"
                };
            }
            catch (OperationCanceledException)
            {
                return "连接超时，检查网络或代理";
            }
            catch (Exception ex)
            {
                return DescribeError(ex);
            }
        }

        // ==================== 类型转换 ====================

        /// <summary>项目类型（本项目的五种）→ CurseForge 的分区编号。</summary>
        public static int ClassIdOf(string projectType) => projectType switch
        {
            ModrinthSearchService.TypeModpack => ClassModpacks,
            ModrinthSearchService.TypeResourcePack => ClassResourcePacks,
            ModrinthSearchService.TypeShader => ClassShaders,
            ModrinthSearchService.TypeDatapack => ClassWorlds,
            _ => ClassMods
        };

        /// <summary>
        /// 加载器 → CurseForge 的 modLoaderType。
        /// 1 Forge / 2 Cauldron / 3 LiteLoader / 4 Fabric / 5 Quilt / 6 NeoForge。
        /// </summary>
        public static CurseLoader ToCurseLoader(ModLoaderKind kind) => kind switch
        {
            ModLoaderKind.Forge => CurseLoader.Forge,
            ModLoaderKind.NeoForge => CurseLoader.NeoForge,
            ModLoaderKind.Fabric => CurseLoader.Fabric,
            ModLoaderKind.Quilt => CurseLoader.Quilt,
            ModLoaderKind.LiteLoader => CurseLoader.LiteLoader,
            _ => CurseLoader.Any
        };

        /// <summary>CurseForge 文件里那个混合数组（版本号 + 加载器 + Client/Server）拆成两份。</summary>
        public static (List<string> Versions, List<string> Loaders) SplitGameVersions(IEnumerable<string>? values)
        {
            var versions = new List<string>();
            var loaders = new List<string>();

            foreach (var raw in values ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(raw))
                    continue;

                var value = raw.Trim();

                // "Client" / "Server" 表示这个文件是客户端还是服务端用的，不是版本也不是加载器
                if (value.Equals("Client", StringComparison.OrdinalIgnoreCase)
                    || value.Equals("Server", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (IsLoaderName(value))
                    loaders.Add(NormalizeLoaderName(value));
                else if (char.IsDigit(value[0]))
                    versions.Add(value);
            }

            return (versions, loaders);
        }

        private static bool IsLoaderName(string value) =>
            value.Equals("Forge", StringComparison.OrdinalIgnoreCase)
            || value.Equals("NeoForge", StringComparison.OrdinalIgnoreCase)
            || value.Equals("Fabric", StringComparison.OrdinalIgnoreCase)
            || value.Equals("Quilt", StringComparison.OrdinalIgnoreCase)
            || value.Equals("LiteLoader", StringComparison.OrdinalIgnoreCase)
            || value.Equals("Rift", StringComparison.OrdinalIgnoreCase)
            || value.Equals("Cauldron", StringComparison.OrdinalIgnoreCase);

        /// <summary>统一成小写写法，和 Modrinth 那条线保持一致（mods 目录里两者混着判断）。</summary>
        private static string NormalizeLoaderName(string value) =>
            value.Equals("NeoForge", StringComparison.OrdinalIgnoreCase) ? "neoforge"
            : value.Equals("LiteLoader", StringComparison.OrdinalIgnoreCase) ? "liteloader"
            : value.ToLowerInvariant();
    }

    /// <summary>CurseForge 的 modLoaderType 枚举值。</summary>
    public enum CurseLoader
    {
        Any = 0,
        Forge = 1,
        Cauldron = 2,
        LiteLoader = 3,
        Fabric = 4,
        Quilt = 5,
        NeoForge = 6
    }

    /// <summary>访问 CurseForge 失败。文案已经是给用户看的中文，上层直接显示即可。</summary>
    public class CurseForgeException : Exception
    {
        public CurseForgeException(string message, Exception? inner) : base(message, inner) { }

        /// <summary>是不是「密钥没被认出来」这一类 403。搜索换路径重试要用它判断。</summary>
        public bool IsMissingKey { get; init; }
    }

    // ==================== 响应模型 ====================

    /// <summary>CurseForge 列表接口的统一外壳：<c>{ data: [...], pagination: {...} }</c>。</summary>
    public sealed class CfListResponse<T>
    {
        [JsonPropertyName("data")] public List<T>? Data { get; set; }
        [JsonPropertyName("pagination")] public CfPagination? Pagination { get; set; }
    }

    /// <summary>单对象接口的外壳：<c>{ data: {...} }</c>。</summary>
    public sealed class CfDataResponse<T>
    {
        [JsonPropertyName("data")] public T? Data { get; set; }
    }

    public sealed class CfPagination
    {
        [JsonPropertyName("index")] public int Index { get; set; }
        [JsonPropertyName("pageSize")] public int PageSize { get; set; }
        [JsonPropertyName("resultCount")] public int ResultCount { get; set; }
        [JsonPropertyName("totalCount")] public long TotalCount { get; set; }
    }

    /// <summary>一页搜索结果。</summary>
    public sealed class CfSearchPage
    {
        public List<CfMod> Mods { get; init; } = new();
        public long TotalCount { get; init; }
    }

    /// <summary>CurseForge 上的一个项目（模组 / 整合包 / 资源包 / 光影 / 世界都长这样）。</summary>
    public sealed class CfMod
    {
        [JsonPropertyName("id")] public int Id { get; set; }

        /// <summary>所属分区（模组 6 / 资源包 12 / 世界 17 / 整合包 4471 / 光影 6552）。核对缓存串号要用。</summary>
        [JsonPropertyName("classId")] public int ClassId { get; set; }

        [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
        [JsonPropertyName("slug")] public string Slug { get; set; } = string.Empty;
        [JsonPropertyName("summary")] public string Summary { get; set; } = string.Empty;
        [JsonPropertyName("downloadCount")] public long DownloadCount { get; set; }
        [JsonPropertyName("dateModified")] public DateTimeOffset? DateModified { get; set; }
        [JsonPropertyName("logo")] public CfLogo? Logo { get; set; }
        [JsonPropertyName("categories")] public List<CfCategory> Categories { get; set; } = new();
        [JsonPropertyName("authors")] public List<CfAuthor> Authors { get; set; } = new();

        /// <summary>图标地址。搜索接口给的是缩略图，够卡片用了。</summary>
        public string? LogoUrl =>
            string.IsNullOrWhiteSpace(Logo?.ThumbnailUrl) ? Logo?.Url : Logo!.ThumbnailUrl;

        /// <summary>作者名（CurseForge 允许多个，只显示第一个）。</summary>
        public string AuthorName => Authors.Count > 0 ? Authors[0].Name : string.Empty;
    }

    public sealed class CfLogo
    {
        [JsonPropertyName("thumbnailUrl")] public string? ThumbnailUrl { get; set; }
        [JsonPropertyName("url")] public string? Url { get; set; }
    }

    public sealed class CfAuthor
    {
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    }

    public sealed class CfCategory
    {
        [JsonPropertyName("id")] public long Id { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
        [JsonPropertyName("slug")] public string Slug { get; set; } = string.Empty;
        [JsonPropertyName("classId")] public int ClassId { get; set; }
        [JsonPropertyName("isClass")] public bool IsClass { get; set; }
    }

    /// <summary>CurseForge 上的一个可下载文件。</summary>
    public sealed class CfFile
    {
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("modId")] public int ModId { get; set; }
        [JsonPropertyName("displayName")] public string DisplayName { get; set; } = string.Empty;
        [JsonPropertyName("fileName")] public string FileName { get; set; } = string.Empty;
        [JsonPropertyName("releaseType")] public int ReleaseType { get; set; }
        [JsonPropertyName("fileDate")] public DateTimeOffset? FileDate { get; set; }
        [JsonPropertyName("fileLength")] public long FileLength { get; set; }
        [JsonPropertyName("downloadCount")] public long DownloadCount { get; set; }
        [JsonPropertyName("downloadUrl")] public string? DownloadUrl { get; set; }
        [JsonPropertyName("gameVersions")] public List<string> GameVersions { get; set; } = new();
        [JsonPropertyName("hashes")] public List<CfHash> Hashes { get; set; } = new();

        /// <summary>SHA1。CurseForge 的 hashes 里 algo=1 是 sha1、2 是 md5。</summary>
        public string? Sha1 => Hashes.FirstOrDefault(h => h.Algo == 1)?.Value;

        /// <summary>发布类型的中文标注（1 正式 / 2 Beta / 3 Alpha）。</summary>
        public string ReleaseLabel => ReleaseType switch
        {
            1 => "正式版",
            2 => "Beta",
            3 => "Alpha",
            _ => string.Empty
        };
    }

    public sealed class CfHash
    {
        [JsonPropertyName("value")] public string Value { get; set; } = string.Empty;
        [JsonPropertyName("algo")] public int Algo { get; set; }
    }
}
