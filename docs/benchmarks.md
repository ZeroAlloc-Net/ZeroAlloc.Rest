---
id: benchmarks
title: Benchmarks
slug: /benchmarks
sidebar_position: 8
description: Performance comparison of ZeroAlloc.Rest vs Refit and raw HttpClient, and serializer throughput across System.Text.Json, MemoryPack, and MessagePack.
---

# Benchmarks

## Methodology

All benchmarks use an in-memory `HttpMessageHandler` that returns a fixed pre-serialized response. This isolates library overhead from network I/O.

The HTTP client table was measured 2026-12-16 on a dedicated laptop, on AC power in the high performance plan:

```
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300)
12th Gen Intel Core i9-12900HK 2.50GHz, 1 CPU, 20 logical and 14 physical cores
.NET SDK 11.0.101
  [Host] : .NET 10.0.16, X64 RyuJIT x86-64-v3
```

> Allocations are exact. Speed is shown as same-run ratios; absolute timings are not published.

Those benchmarks ran out of process in three launches, not pinned to cores. Their ratios are the mean
of the per-launch ratios, with the lowest and highest of the three launches in brackets. Refit 16.4.0.

The [serializer](#serializer-throughput-systemtextjson-vs-memorypack-vs-messagepack) and
[response body](#response-bodies-buffered-vs-streamresponses) tables are older. They were measured
2026-10-21 on the same processor with .NET SDK 10.0.402 and .NET 10.0.13, also out of process in three
launches, but pinned to two performance cores. Their ratios come from one run. MemoryPack 1.21.4,
MessagePack 3.1.12.

Source: `tests/ZeroAlloc.Rest.Benchmarks/`

---

## HTTP client: ZeroAlloc.Rest vs Refit vs raw HttpClient

The measured time covers URL building, request construction, body serialization, sending, and response deserialization. Serializer: System.Text.Json (camelCase defaults). Response body: `{ "id": 1, "name": "Alice" }`.

<!-- BENCH:START -->
_Last refreshed: 2026-12-16_

Each row's time relative to the hand-written `HttpClient` call of the same shape (`HandWritten_*`: the same URL, `Accept` header and serializer as the generated call, with a body written to a buffer and sent from it), and ZeroAlloc.Rest's time against Refit's.

| Call | Raw `HttpClient` | ZeroAlloc.Rest | Refit | ZeroAlloc.Rest vs Refit | Allocated: hand-written / raw / ZA / Refit |
|---|---:|---:|---:|---:|---:|
| GET | 0.87 (0.85–0.89) | 1.07 (1.04–1.09) | 1.52 (1.47–1.57) | **1.42× faster** (1.41–1.44) | 1,584 / 1,408 / **1,584** / 2,056 B |
| POST | 0.86 (0.85–0.87) | 1.08 (1.07–1.10) | 1.36 (1.35–1.37) | **1.26× faster** (1.25–1.26) | 2,296 / 1,744 / **2,024** / 2,816 B |
| GET with query parameter | 0.89 (0.88–0.90) | 1.08 (1.07–1.10) | 1.55 (1.54–1.56) | **1.43× faster** (1.41–1.44) | 1,616 / 1,480 / **1,616** / 2,128 B |
| DELETE | 0.78 (0.68–0.85) | 1.01 (0.88–1.11) | 1.16 (1.03–1.27) | **1.16× faster** (1.14–1.17) | 1,312 / 1,136 / **1,312** / 1,416 B |
| GET returning `Result<T, HttpError>` | 0.88 (0.87–0.89) | 1.09 (1.08–1.11) | — | Refit lacks `Result<T>` | 1,544 / 1,352 / **1,632** / — B |

The allocation column is exact: BenchmarkDotNet's allocated bytes divided by the operation count, from the log, measured on the machine above on 2026-12-16. It is not the figure of `GetCallAllocationTests`; see [Allocation per call](#allocation-per-call). The DELETE baseline is the noisiest, which is why its ranges are wide.

ZeroAlloc.Rest is **1.2–1.4× faster than Refit** across every shape of call (GET / POST / GET-with-query / DELETE) and allocates **1.1–1.4× less**. It runs at 1.01–1.09× the hand-written baseline, which sends the same headers and uses the same serializer. The raw `HttpClient` rows send no `Accept` header, and all but the query parameter row, which escapes its value, use a literal URL. They run at 0.78–0.89× that baseline; the difference is work the generated call has to do. The generated `Result<T, HttpError>` call allocates 88 B more than its hand-written baseline. The POST row allocates 272 B less than the hand-written call. The earlier table, from 2026-10-21, ran before the 64 B body-write saving and put the ZeroAlloc POST at 2,088 B.
<!-- BENCH:END -->

### Interpretation

**GET / POST:** ZeroAlloc.Rest runs at roughly 1.07–1.08× the hand-written baseline, covering the generated call frame and serialization dispatch. Refit pays for reflection-based attribute scanning and expression-tree invocation on every call: 1.36–1.52× the baseline.

**Query parameters:** ZeroAlloc.Rest writes the route, the escaped values and the query string into one stack buffer and allocates only the final URL string; values of BCL types such as `int`, `Guid` or `DateTimeOffset` are formatted straight into that buffer, without an intermediate string. Refit rebuilds the URL via reflection on every call, landing at 1.55× the baseline, the widest gap in the table, level with the plain GET.

**DELETE (void return):** No deserialization path, so all three are closest here: ZeroAlloc.Rest at 1.01× the hand-written call, Refit at 1.16×. The hand-written DELETE baseline is the noisiest of the five, so read these as close to parity.

**Result<T, HttpError>:** ZA's typed-error return costs 1.09× its hand-written equivalent, the same as a plain GET within the spread, and allocates 88 B more. Refit has no equivalent surface.

**Allocations:** ZeroAlloc.Rest allocates 1.0–1.2× of raw `HttpClient` per call, and no more than the hand-written call except for the `Result<T, HttpError>` row. Refit allocates 1.25–1.6× of raw.

---

## Allocation per call

Allocation is pinned by `GetCallAllocationTests` with `AllocationGate`: a generated GET of a small DTO against an in-memory handler allocates **1,688 B per call** on .NET 10 x64, exactly what the same request written by hand allocates. This is a different measurement from the 1,584 B in the table above, which is BenchmarkDotNet's figure for the same GET: `AllocationGate` counts the calling thread over a synchronous stub, on Linux in CI, and BenchmarkDotNet's run was on Windows with .NET 10.0.16. Running the benchmark's stub and DTO class under `AllocationGate` also reads 1,688 B, so the 104 B is the measuring method and runtime, not a different call. Compare figures within one measurement, never across the two. On .NET 11 both are 1,696 B, because its `HttpClient.SendAsync` allocates 8 B more. Most of it is `HttpClient`, the request and response objects and the DTO. The generated call adds a 40 B URL string and 136 B for its per-request `Accept` header over a bare `HttpClient.GetAsync` with a literal URL.

The 136 B is what `HttpClient` charges for sending any header, not a cost of how the generated code adds it. `HttpClient.SendAsync` merges `DefaultRequestHeaders` into each request's own header collection, which allocates the same header store and entry that `TryAddWithoutValidation` does. Measured over one `HttpClient` and a stub handler, a GET allocates 1,192 B per call whether `Accept` is added per request or set once on `DefaultRequestHeaders`, and 1,056 B only when no `Accept` is sent at all. Moving the header to `DefaultRequestHeaders` would therefore save nothing, while changing what goes on the wire: stream-returning methods would start sending `Accept: application/json`, and a request-level `Accept` header would suppress the serializer's content type. The per-request header stays by design; see [#441](https://github.com/ZeroAlloc-Net/ZeroAlloc.Rest/issues/441).

The same gates pin the other paths. Each figure below is a whole call on .NET 10 x64, except the last, which is one event; whole calls cost 8 B more on `net11.0`. The POST and listener rows go through a stub that answers with an empty 200. The 404 and throwing rows go through a stub that builds its response, with eight headers and a body, on every call, so they include what that stub allocates. The one event is not a whole call: the gate reads a stream of 1 and of 101 events and divides the difference by 100, so it holds no per-call cost and no `net11.0` increment. Its events repeat one event name, carry a five-character text and keep the id of the first event. An event with a new name or id also allocates that string, and a longer text allocates more.

| Call | Allocated per call |
|---|---:|
| POST with a JSON body (`NoListenerAllocationTests`) | 1,784 B |
| GET with a meter listener attached | 1,224 B |
| 404 `Result<T, HttpError>`, default body cap | 2,936 B |
| 404 `Result<T, HttpError>`, `MaxErrorBodyBytes = 16` | 2,888 B |
| 404 `Result<T, HttpError>`, `MaxErrorBodyBytes = 0` | 2,712 B |
| 404 `Result<T, HttpError>`, buffered body sent without a `Content-Length` | 2,928 B |
| 404 `Result<T, HttpError>` with `StreamResponses`, body of unknown length | 2,664 B |
| 404 mapped to a domain error | 2,960 B |
| Throwing method on a 404 (`HttpErrorException`, with its stack trace) | up to 3,920 B |
| One event of an `[EventStream]` of `ServerSentEvent<T>` | 160 B |

`HttpError.Headers` is built from one flat array. Before, the eight headers were copied into a `Dictionary`,
a list per header and a read-only wrapper per header, and building it from one array saves 1,512 B per
failed call for the 404 rows. The body write used to build a
`MediaTypeHeaderValue` per call, 64 B, the status code was boxed per call under a meter listener, 24 B,
and the reader decoded the event name and id again for every event, 56 B.

---

## Serializer throughput: System.Text.Json vs MemoryPack vs MessagePack

Measured in isolation — serialize or deserialize a single `{ "id": 42, "name": "Alice" }` object. Baseline: `Serialize_SystemTextJson`.

| Method | Ratio | Launch range | Allocated |
|---|---:|---:|---:|
| Serialize_SystemTextJson | 1.00 | | 608 B |
| Serialize_MemoryPack | **0.40** | 0.40–0.41 | 416 B |
| Serialize_MessagePack | 1.01 | 0.90–1.04 | 416 B |
| | | | |
| Deserialize_SystemTextJson | 1.79 | 1.77–1.81 | 200 B |
| Deserialize_MemoryPack | **0.49** | 0.48–0.50 | 200 B |
| Deserialize_MessagePack | 1.13 | 1.10–1.17 | 200 B |

### Interpretation

**MemoryPack** is the clear throughput winner: 2.5× faster to serialize and 3.7× faster to deserialize than System.Text.Json. It requires `[MemoryPackable]` on your DTOs and uses a proprietary binary wire format — not suitable for public HTTP APIs but ideal for internal service-to-service communication.

**MessagePack** serializes at parity with STJ but deserializes ~1.6× faster, and serializes with less allocation (416 B against 608 B). Uses the widely-supported MessagePack binary format. Requires `[MessagePackObject]` / `[Key]` attributes on DTOs.

**System.Text.Json** has no DTO annotation requirements and produces human-readable JSON — the right default for public APIs. It is the slowest of the three here. All three deserializers allocate the same 200 B, the deserialized object itself.

Use `options.UseSerializer(new MemoryPackRestSerializer(types => types.Add<UserDto>()))` or `options.UseSerializer<MessagePackRestSerializer>()` to switch serializers in your client registration. MemoryPack needs each `[MemoryPackable]` type registered; see [Serialization](serialization.md#memorypack).

---

## Response bodies: buffered vs `StreamResponses`

`ResponseBodyBenchmarks` reads the same JSON `UserDto[]` response through a generated client, once
with the default buffering and once with [`StreamResponses`](advanced.md#streaming-responses). The
in-memory handler answers with a `Content-Length` and a stream that cannot seek, as a connection
does. `Users` sets the body size: 1 user is about 25 bytes, 1000 users about 30 KB.

| Method | Users | Allocated | Alloc Ratio |
|---|---:|---:|---:|
| Buffered | 1 | 2,112 B | 1.00 |
| Streamed | 1 | 1,992 B | 0.94 |
| Buffered | 1000 | 127,296 B | 1.00 |
| Streamed | 1000 | 98,425 B | 0.77 |

Streaming removes the copy `HttpClient` makes of the body, about 28 KB for the 30 KB body. What
remains is the deserialized array. Streamed takes 0.97× and 1.02× the buffered time for 1 and
1000 users, within the launch spread of each other.

`MemoryPackBodyBenchmarks` measures `MemoryPackRestSerializer` on its own. It reads a body through
pooled buffers that it clears before returning them, so for 1000 users, about 20 KB, reading a
body allocates 80 KB, which is the result, instead of 122 KB from a stream that cannot seek or
101 KB from a seekable one. Writing a body allocates nothing instead of 64 KB;
`MemoryPackSerializerBufferTests` pins the write at 0 B.

---

## How to reproduce

```sh
cd tests/ZeroAlloc.Rest.Benchmarks
dotnet run -c Release -- --filter "*" --launchCount 3
```

BenchmarkDotNet requires Release mode. Debug builds produce incorrect numbers. `--filter "*"` runs
every benchmark class; without a filter, BenchmarkDotNet asks which class to run. To run one class,
name it, for example `--filter "*ResponseBodyBenchmarks*"`.
