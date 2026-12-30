using System.Globalization;
using System.Net.Http;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Refit;
using System.Text.Json;
using ZeroAlloc.Rest;
using ZeroAlloc.Rest.SystemTextJson;
using ZeroAlloc.Results;

namespace ZeroAlloc.Rest.Benchmarks;

// ── Benchmarks ────────────────────────────────────────────────────────────────

// One baseline per category, so the Ratio column of each shape compares with that shape's own
// baseline. The baseline is a hand-written call of equal work: the same URL built the same way,
// the same Accept header, the same serializer, a body written to a buffer and sent from it, and
// the status checked. The RawHttpClient rows keep the plainer calls the published tables were
// measured against; they are not baselines.
[MemoryDiagnoser]
[SimpleJob]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class RestClientBenchmarks
{
    private static readonly Uri s_baseUri = new("http://localhost/");
    private static readonly UserDto s_testUser = new() { Id = 1, Name = "Alice" };
    private static readonly JsonSerializerOptions s_jsonOptions =
        new(JsonSerializerDefaults.Web);

    private readonly SystemTextJsonSerializer _serializer = new();
    private IZeroAllocUserApi _zeroAlloc = null!;
    private IRefitUserApi _refit = null!;
    private HttpClient _rawHttp = null!;
    private HttpClient _zeroAllocHttpClient = null!;
    private HttpClient _refitHttpClient = null!;
    private InMemoryHandler _handler = null!;

    [GlobalSetup]
    public void Setup()
    {
        _handler = new InMemoryHandler(s_testUser);

        // ZeroAlloc.Rest: instantiate the source-generated client directly
        _zeroAllocHttpClient = new HttpClient(_handler) { BaseAddress = s_baseUri };
        _zeroAlloc = new ZeroAllocUserApiClient(_zeroAllocHttpClient, new SystemTextJsonSerializer());

        // Refit: reflection-based client
        _refitHttpClient = new HttpClient(_handler) { BaseAddress = s_baseUri };
        _refit = RestService.For<IRefitUserApi>(_refitHttpClient);

        // Raw HttpClient: manual JSON deserialization (true baseline)
        _rawHttp = new HttpClient(_handler) { BaseAddress = s_baseUri };
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _rawHttp.Dispose();
        _zeroAllocHttpClient.Dispose();
        _refitHttpClient.Dispose();
        _handler.Dispose();
    }

    // ── GET ───────────────────────────────────────────────────────────────────

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Get")]
    public async Task<UserDto?> HandWritten_Get()
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, string.Create(CultureInfo.InvariantCulture, $"/users/{1}"));
        request.Headers.TryAddWithoutValidation("Accept", _serializer.ContentType);
        using var response = await _rawHttp.SendAsync(request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        return await _serializer.DeserializeAsync<UserDto>(stream).ConfigureAwait(false);
    }

    [Benchmark]
    [BenchmarkCategory("Get")]
    public async Task<UserDto?> RawHttpClient_Get()
    {
        using var response = await _rawHttp.GetAsync("/users/1").ConfigureAwait(false);
        var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<UserDto>(stream, s_jsonOptions)
            .ConfigureAwait(false);
    }

    [Benchmark]
    [BenchmarkCategory("Get")]
    public Task<UserDto> ZeroAlloc_Get() => _zeroAlloc.GetUserAsync(1);

    [Benchmark]
    [BenchmarkCategory("Get")]
    public Task<UserDto> Refit_Get() => _refit.GetUserAsync(1);

    // ── POST ──────────────────────────────────────────────────────────────────

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Post")]
    public async Task<UserDto?> HandWritten_Post()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/users");
        request.Headers.TryAddWithoutValidation("Accept", _serializer.ContentType);
        var buffer = new MemoryStream();
        await _serializer.SerializeAsync(buffer, s_testUser).ConfigureAwait(false);
        request.Content = new ByteArrayContent(buffer.GetBuffer(), 0, (int)buffer.Length);
        request.Content.Headers.TryAddWithoutValidation("Content-Type", _serializer.ContentType);
        using var response = await _rawHttp.SendAsync(request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        return await _serializer.DeserializeAsync<UserDto>(stream).ConfigureAwait(false);
    }

    [Benchmark]
    [BenchmarkCategory("Post")]
    public async Task<UserDto?> RawHttpClient_Post()
    {
        var json = JsonSerializer.Serialize(s_testUser, s_jsonOptions);
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var response = await _rawHttp.PostAsync("/users", content).ConfigureAwait(false);
        var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<UserDto>(stream, s_jsonOptions)
            .ConfigureAwait(false);
    }

    [Benchmark]
    [BenchmarkCategory("Post")]
    public Task<UserDto> ZeroAlloc_Post() => _zeroAlloc.CreateUserAsync(s_testUser);

    [Benchmark]
    [BenchmarkCategory("Post")]
    public Task<UserDto> Refit_Post() => _refit.CreateUserAsync(s_testUser);

    // ── GET with query param (tests URL builder) ──────────────────────────────

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Query")]
    public async Task<UserDto?> HandWritten_QueryParam()
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, string.Create(CultureInfo.InvariantCulture, $"/users/{1}?tag={Uri.EscapeDataString("vip")}"));
        request.Headers.TryAddWithoutValidation("Accept", _serializer.ContentType);
        using var response = await _rawHttp.SendAsync(request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        return await _serializer.DeserializeAsync<UserDto>(stream).ConfigureAwait(false);
    }

    [Benchmark]
    [BenchmarkCategory("Query")]
    public async Task<UserDto?> RawHttpClient_QueryParam()
    {
        var url = $"/users/1?tag={Uri.EscapeDataString("vip")}";
        using var response = await _rawHttp.GetAsync(url).ConfigureAwait(false);
        var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<UserDto>(stream, s_jsonOptions)
            .ConfigureAwait(false);
    }

    [Benchmark]
    [BenchmarkCategory("Query")]
    public Task<UserDto> ZeroAlloc_QueryParam() => _zeroAlloc.GetUserWithTagAsync(1, "vip");

    [Benchmark]
    [BenchmarkCategory("Query")]
    public Task<UserDto> Refit_QueryParam() => _refit.GetUserWithTagAsync(1, "vip");

    // ── DELETE (void return) ──────────────────────────────────────────────────

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Delete")]
    public async Task HandWritten_Delete()
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Delete, string.Create(CultureInfo.InvariantCulture, $"/users/{1}"));
        request.Headers.TryAddWithoutValidation("Accept", _serializer.ContentType);
        using var response = await _rawHttp.SendAsync(request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    [Benchmark]
    [BenchmarkCategory("Delete")]
    public Task RawHttpClient_Delete() => _rawHttp.DeleteAsync("/users/1");

    [Benchmark]
    [BenchmarkCategory("Delete")]
    public Task ZeroAlloc_Delete() => _zeroAlloc.DeleteUserAsync(1);

    [Benchmark]
    [BenchmarkCategory("Delete")]
    public Task Refit_Delete() => _refit.DeleteUserAsync(1);

    // ── Result<T, HttpError> (typed error return, success path) ──────────────

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Result")]
    public async Task<bool> HandWritten_Result()
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, string.Create(CultureInfo.InvariantCulture, $"/users/{1}/result"));
        request.Headers.TryAddWithoutValidation("Accept", _serializer.ContentType);
        using var response = await _rawHttp.SendAsync(request).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return false;
        var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        var dto = await _serializer.DeserializeAsync<UserDto>(stream).ConfigureAwait(false);
        return dto != null;
    }

    [Benchmark]
    [BenchmarkCategory("Result")]
    public async Task<bool> RawHttpClient_Result()
    {
        using var response = await _rawHttp.GetAsync("/users/1/result").ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var dto = await JsonSerializer.DeserializeAsync<UserDto>(stream, s_jsonOptions).ConfigureAwait(false);
            return dto != null;
        }
        return false;
    }

    [Benchmark]
    [BenchmarkCategory("Result")]
    public async Task<bool> ZeroAlloc_Result()
    {
        var result = await _zeroAlloc.GetUserResultAsync(1).ConfigureAwait(false);
        return result.IsSuccess;
    }
}
