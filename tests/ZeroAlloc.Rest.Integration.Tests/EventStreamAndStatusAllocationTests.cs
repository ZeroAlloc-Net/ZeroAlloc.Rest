using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Xunit;
using ZeroAlloc.Rest.Integration.Tests.TestInterfaces;
using ZeroAlloc.Rest.SystemTextJson;
using ZeroAlloc.TestHelpers;

namespace ZeroAlloc.Rest.Integration.Tests;

/// <summary>
/// What a generated client allocates for each event of an <c>[EventStream]</c>, and for each
/// call while a meter listener is attached.
/// </summary>
/// <remarks>
/// In the telemetry collection, so no other test's MeterListener enables the instruments while
/// the event stream gate measures, and so the listener of the status gate does not reach them.
/// </remarks>
[Collection("rest-telemetry-non-parallel")]
public sealed class EventStreamAndStatusAllocationTests
{
    private const int Iterations = 200;
    private const int FewEvents = 1;
    private const int ManyEvents = 101;

    // The bytes one event costs: the event is read from a buffer, so what remains is the
    // deserialized Delta and its text, and the strings that name the event and its id. The first
    // event sets the id, and the id persists, so every event after it repeats both names.
    // Before the reader kept the strings it decoded, an event allocated 216 B: 56 B more, the event
    // name and the id decoded again.
    private const int BytesPerEvent = 160;

    [OptimizedBuildFact]
    public void EventStream_AllocatesTheMeasuredBytesPerEvent()
    {
        var few = MeasureEnumeration(FewEvents);
        var many = MeasureEnumeration(ManyEvents);

        var perEvent = (many - few) / (double)(ManyEvents - FewEvents);
        Assert.Equal(BytesPerEvent, perEvent);
    }

    // With a meter listener attached, which is the usual production state under OpenTelemetry, a
    // call records its count and duration with the status code as a tag. The tag is an object, so
    // the code is boxed unless the generated client reuses a boxed value. The figure is the
    // ping call of NoListenerAllocationTests plus the listener path: the response tags, the
    // measurement callbacks, and the boxed status code.
    [OptimizedBuildFact]
    public void CallWithMeterListener_AllocatesTheMeasuredBytes()
    {
        using var listener = new MeterListener
        {
            InstrumentPublished = static (instrument, l) =>
            {
                if (string.Equals(instrument.Meter.Name, "ZeroAlloc.Rest", StringComparison.Ordinal))
                    l.EnableMeasurementEvents(instrument);
            },
        };
        listener.SetMeasurementEventCallback<long>(static (_, _, _, _) => { });
        listener.SetMeasurementEventCallback<double>(static (_, _, _, _) => { });
        listener.Start();
        using var http = new HttpClient(new StubHandler(static (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))))
        {
            BaseAddress = new Uri("http://localhost/"),
        };
        IPingApi api = new PingApiClient(http, new SystemTextJsonSerializer());

        ExactBytes.Assert(
            ListenerBytesPerCall + RuntimeAllocation.Net11ExtraBytes, 1_000,
            () => SynchronousCall.Require(api.PingAsync()),
            "generated GET with a meter listener attached");
    }

    // Before the status code was boxed once, 1,248 B: 24 B more, one box.
    private const int ListenerBytesPerCall = 1_224;

    private static long MeasureEnumeration(int events)
    {
        var body = BuildBody(events);
        using var http = new HttpClient(new StubHandler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new BufferContent(body) })))
        {
            BaseAddress = new Uri("http://localhost/"),
        };
        IEventApi api = new EventApiClient(http, new SystemTextJsonSerializer(), new EventApiErrorMapper());

        return AllocationGate.MeasureBytesPerCall(Iterations, () => Drain(api.StreamDeltasAsync()));
    }

    private static void Drain(IAsyncEnumerable<ServerSentEvent<Delta>> events)
    {
        var enumerator = events.GetAsyncEnumerator();
        while (Complete(enumerator.MoveNextAsync()))
        {
        }
        Complete(enumerator.DisposeAsync());
    }

    private static bool Complete(ValueTask<bool> step)
    {
        if (!step.IsCompletedSuccessfully)
            throw new InvalidOperationException("The event stream did not complete synchronously.");
        return step.Result;
    }

    private static void Complete(ValueTask step)
    {
        if (!step.IsCompletedSuccessfully)
            throw new InvalidOperationException("The event stream did not complete synchronously.");
    }

    private static byte[] BuildBody(int events)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < events; i++)
        {
            sb.Append(i == 0 ? "event: delta\nid: 7\n" : "event: delta\n")
                .Append("data: {\"text\":\"hello\"}\n\n");
        }
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    // The response body is one buffer, read through a MemoryStream.
    private sealed class BufferContent : HttpContent
    {
        private readonly byte[] _bytes;

        public BufferContent(byte[] bytes)
        {
            _bytes = bytes;
            Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => stream.WriteAsync(_bytes, 0, _bytes.Length);

        protected override Task<Stream> CreateContentReadStreamAsync()
            => Task.FromResult<Stream>(new MemoryStream(_bytes, writable: false));

        protected override bool TryComputeLength(out long length)
        {
            length = _bytes.Length;
            return true;
        }
    }
}
