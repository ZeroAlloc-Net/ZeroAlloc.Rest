using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Xunit;
using ZeroAlloc.Rest.Attributes;
using ZeroAlloc.Rest.Integration.Tests.TestInterfaces;
using ZeroAlloc.Rest.SystemTextJson;
using ZeroAlloc.Results;
using ZeroAlloc.TestHelpers;

namespace ZeroAlloc.Rest.Integration.Tests;

[ZeroAllocRestClient(MaxErrorBodyBytes = 16)]
public interface ICappedFailureApi
{
    [Get("/users/{id}/result")]
    Task<Result<UserDto, HttpError>> GetUserResultAsync(int id, CancellationToken ct = default);
}

[ZeroAllocRestClient(MaxErrorBodyBytes = 0)]
public interface IUnreadFailureApi
{
    [Get("/users/{id}/result")]
    Task<Result<UserDto, HttpError>> GetUserResultAsync(int id, CancellationToken ct = default);
}

[ZeroAllocRestClient(StreamResponses = true)]
public interface IStreamedFailureApi
{
    [Get("/users/{id}/result")]
    Task<Result<UserDto, HttpError>> GetUserResultAsync(int id, CancellationToken ct = default);
}

public sealed record FailureDomainError(int Status);

public sealed class FailureDomainErrorMapper : IHttpErrorMapper<FailureDomainError>
{
    public FailureDomainError Map(HttpError error) => new((int)error.StatusCode);
}

[ZeroAllocRestClient]
[ErrorMapper(typeof(FailureDomainErrorMapper))]
public interface IMappedFailureApi
{
    [Get("/users/{id}/mapped")]
    Task<Result<UserDto, FailureDomainError>> GetUserAsync(int id, CancellationToken ct = default);
}

/// <summary>
/// The failure path of a generated call: a non-2xx response with about eight headers,
/// read through the client into an <see cref="HttpError"/>, and the same for a call whose
/// response is still pending when the client awaits it. Before this gate the failure path had
/// no allocation gate at all.
/// </summary>
/// <remarks>
/// The stub builds a fresh response, with its eight headers and a body, on every call, so each
/// figure includes what the stub costs. In the telemetry collection, so no MeterListener of another
/// test enables the instruments while this measures.
/// </remarks>
[Collection("rest-telemetry-non-parallel")]
public sealed class FailurePathAllocationTests
{
    private const int Iterations = 1_000;

    // Measured on .NET 10 x64, Release, each figure the whole call including the stub's response.
    // Before the headers of an HttpError were built from one flat array, the same calls read
    // 4,448 B (default cap), 4,400 B (cap 16), 4,224 B (reading off), 4,440 B (no Content-Length),
    // 4,472 B (mapped) and 5,360 B (throwing): 1,512 B more each, eight headers copied into a
    // Dictionary, a List and a ReadOnlyCollection apiece.

    // The figure of a call that suspends once and is resumed on the measuring thread: the generated
    // call and the hand-written one read the same. net11.0 allocates 96 B more for the suspension,
    // in the hand-written call as well.
#if NET11_0_OR_GREATER
    private const long PendingBytesPerCall = 1_456 + 96;
#else
    private const long PendingBytesPerCall = 1_456;
#endif

    private static readonly byte[] ProblemBody =
        Encoding.UTF8.GetBytes("""{"type":"validation","code":"field_required","field":"name"}""");

    [OptimizedBuildFact]
    public void NotFoundResult_DefaultCap_AllocatesTheMeasuredBytes()
    {
        using var http = CreateHttpClient(static () => NotFound(known: true));
        IUserApi api = new UserApiClient(http, new SystemTextJsonSerializer());

        ExactBytes.Assert(
            2_936 + RuntimeAllocation.Net11ExtraBytes, Iterations,
            () => SynchronousCall.Require(api.GetUserResultAsync(1)),
            "404 Result, default MaxErrorBodyBytes, 8 headers");
    }

    [OptimizedBuildFact]
    public void NotFoundResult_CappedBody_AllocatesTheMeasuredBytes()
    {
        using var http = CreateHttpClient(static () => NotFound(known: true));
        ICappedFailureApi api = new CappedFailureApiClient(http, new SystemTextJsonSerializer());

        ExactBytes.Assert(
            2_888 + RuntimeAllocation.Net11ExtraBytes, Iterations,
            () => SynchronousCall.Require(api.GetUserResultAsync(1)),
            "404 Result, MaxErrorBodyBytes = 16 (body truncated), 8 headers");
    }

    [OptimizedBuildFact]
    public void NotFoundResult_BodyReadingOff_AllocatesTheMeasuredBytes()
    {
        using var http = CreateHttpClient(static () => NotFound(known: true));
        IUnreadFailureApi api = new UnreadFailureApiClient(http, new SystemTextJsonSerializer());

        ExactBytes.Assert(
            2_712 + RuntimeAllocation.Net11ExtraBytes, Iterations,
            () => SynchronousCall.Require(api.GetUserResultAsync(1)),
            "404 Result, MaxErrorBodyBytes = 0, 8 headers");
    }

    [OptimizedBuildFact]
    public void NotFoundResult_BufferedBodyWithoutContentLength_AllocatesTheMeasuredBytes()
    {
        using var http = CreateHttpClient(static () => NotFound(known: false));
        IUserApi api = new UserApiClient(http, new SystemTextJsonSerializer());

        ExactBytes.Assert(
            2_928 + RuntimeAllocation.Net11ExtraBytes, Iterations,
            () => SynchronousCall.Require(api.GetUserResultAsync(1)),
            "404 Result, buffered body sent without a Content-Length, 8 headers");
    }

    // The default call above buffers the response, which gives its body a length. Only a streamed
    // one reaches the reader for a body of unknown length: its content refuses to be buffered.
    [OptimizedBuildFact]
    public void NotFoundResult_StreamedBodyOfUnknownLength_AllocatesTheMeasuredBytes()
    {
        using var http = CreateHttpClient(static () => NotFound(new StreamedContent(ProblemBody)));
        IStreamedFailureApi api = new StreamedFailureApiClient(http, new SystemTextJsonSerializer());

        ExactBytes.Assert(
            2_664 + RuntimeAllocation.Net11ExtraBytes, Iterations,
            () => SynchronousCall.Require(api.GetUserResultAsync(1)),
            "404 Result, StreamResponses, body of unknown length, 8 headers");
    }

    [OptimizedBuildFact]
    public void MappedError_AllocatesTheMeasuredBytes()
    {
        using var http = CreateHttpClient(static () => NotFound(known: true));
        IMappedFailureApi api = new MappedFailureApiClient(http, new SystemTextJsonSerializer(), new FailureDomainErrorMapper());

        ExactBytes.Assert(
            2_960 + RuntimeAllocation.Net11ExtraBytes, Iterations,
            () => SynchronousCall.Require(api.GetUserAsync(1)),
            "404 mapped to a domain error, 8 headers");
    }

    [OptimizedBuildFact]
    public void ThrowingVoidMethod_OnNonSuccess_AllocatesTheMeasuredBytes()
    {
        using var http = CreateHttpClient(static () => NotFound(known: true));
        IUserApi api = new UserApiClient(http, new SystemTextJsonSerializer());

        // The thrown HttpErrorException, with its stack trace, is part of the figure, and the trace's
        // size depends on the frames above the test: 3,848 B alone, 3,920 B inside the whole suite.
        // So this one is an upper bound, where the others are held to the byte.
        AllocationGate.AssertBudget(
            3_920 + RuntimeAllocation.Net11ExtraBytes, Iterations,
            () =>
            {
                try
                {
                    SynchronousCall.Require(api.DeleteUserAsync(1));
                }
                catch (HttpErrorException)
                {
                }
            },
            "DELETE on a 404, throwing HttpErrorException, 8 headers");
    }

    // A pending call: the stub's response is released only after the call has returned an incomplete
    // task, so the generated async method always suspends, and the figures hold the state machine box
    // and the continuation of every await on the way. The release runs those continuations inline, so
    // the whole call stays on the measuring thread. A stub that answers after a thread-pool hop
    // instead can finish before the caller awaits it, and then the call never suspends.
    [OptimizedBuildFact]
    public void PendingGet_AllocatesNoMoreThanHandWritten()
    {
        var serializer = new SystemTextJsonSerializer();
        TaskCompletionSource<HttpResponseMessage>? pending = null;
        using var http = new HttpClient(new StubHandler((_, _) =>
        {
            pending = new TaskCompletionSource<HttpResponseMessage>();
            return pending.Task;
        }))
        {
            BaseAddress = new Uri("http://localhost/"),
        };
        IPingApi api = new PingApiClient(http, serializer);

        // Continuations run inline only without a SynchronizationContext, and xUnit installs one.
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            Action handWrittenCall = () => Resume(HandWrittenPingAsync(http, serializer));
            Action generatedCall = () => Resume(api.PingAsync());

            // On net11.0 the first measurement in the process reads 16 B less than every later one,
            // whichever of the two calls it measures. So one pass of each is discarded.
            _ = AllocationGate.MeasureBytesPerCall(Iterations, handWrittenCall);
            _ = AllocationGate.MeasureBytesPerCall(Iterations, generatedCall);

            var handWritten = AllocationGate.MeasureBytesPerCall(Iterations, handWrittenCall);
            var generated = AllocationGate.MeasureBytesPerCall(Iterations, generatedCall);

            Assert.Equal((PendingBytesPerCall, PendingBytesPerCall), (generated, handWritten));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
        }

        void Resume(Task call)
        {
            if (call.IsCompleted)
                throw new InvalidOperationException("The call completed before its response was released, so it never suspended.");
            pending!.SetResult(new HttpResponseMessage(HttpStatusCode.OK));
            SynchronousCall.Require(call);
        }
    }

    private static async Task HandWrittenPingAsync(HttpClient http, SystemTextJsonSerializer serializer)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "ping");
        request.Headers.TryAddWithoutValidation("Accept", serializer.ContentType);
        using var response = await http.SendAsync(request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    private static HttpClient CreateHttpClient(Func<HttpResponseMessage> respond) =>
        new(new StubHandler((_, _) => Task.FromResult(respond())))
        {
            BaseAddress = new Uri("http://localhost/"),
        };

    // Eight headers: five custom ones, which HttpClient keeps as raw strings, and three it parses,
    // two on the response and Content-Type and Content-Language on the content.
    private static HttpResponseMessage NotFound(bool known) =>
        NotFound(known ? new ByteArrayContent(ProblemBody) : new UnknownLengthContent(ProblemBody));

    private static HttpResponseMessage NotFound(HttpContent content)
    {
        content.Headers.ContentType = new MediaTypeHeaderValue("application/problem+json");
        var response = new HttpResponseMessage(HttpStatusCode.NotFound) { Content = content };
        var headers = response.Headers;
        headers.TryAddWithoutValidation("X-Request-Id", "req-9");
        headers.TryAddWithoutValidation("X-RateLimit-Limit", "100");
        headers.TryAddWithoutValidation("X-RateLimit-Remaining", "0");
        headers.TryAddWithoutValidation("X-RateLimit-Reset", "1700000000");
        headers.TryAddWithoutValidation("Server", "stub");
        headers.TryAddWithoutValidation("Retry-After", "30");
        content.Headers.TryAddWithoutValidation("Content-Language", "nl-NL");
        return response;
    }

    private sealed class UnknownLengthContent(byte[] bytes) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => stream.WriteAsync(bytes, 0, bytes.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class StreamedContent(byte[] bytes) : HttpContent
    {
        protected override Task<Stream> CreateContentReadStreamAsync()
            => Task.FromResult<Stream>(new MemoryStream(bytes, writable: false));

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => throw new NotSupportedException("The response was buffered, so its length is known.");

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
