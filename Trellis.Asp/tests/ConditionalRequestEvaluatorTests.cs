namespace Trellis.Asp.Tests;

using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

/// <summary>
/// Tests for <see cref="ConditionalRequestEvaluator"/> — RFC 9110 §13.2.2 conditional request evaluation.
/// </summary>
public class ConditionalRequestEvaluatorTests
{
    #region No conditional headers

    [Fact]
    public void Evaluate_NoConditionalHeaders_ReturnsProcess()
    {
        var request = new DefaultHttpContext().Request;
        request.Method = HttpMethods.Get;
        var metadata = RepresentationMetadata.WithStrongETag("abc123");

        var decision = ConditionalRequestEvaluator.Evaluate(request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionsSatisfied);
    }

    #endregion

    #region ETag list comparisons

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Evaluate_ETagList_LateMatchDoesNotAllocateMoreThanEarlyMatch(bool useIfMatch)
    {
        const int iterations = 64;
        var request = new DefaultHttpContext().Request;
        request.Method = HttpMethods.Get;
        var first = new string('a', 32);
        var last = new string('c', 32);
        var prefix = useIfMatch ? "" : "W/";
        request.Headers[useIfMatch ? HeaderNames.IfMatch : HeaderNames.IfNoneMatch] =
            $"{prefix}\"{first}\", {prefix}\"{new string('b', 32)}\", {prefix}\"{last}\"";
        var earlyMatch = RepresentationMetadata.WithStrongETag(first);
        var lateMatch = RepresentationMetadata.WithStrongETag(last);
        var expected = useIfMatch ? ConditionalDecision.PreconditionsSatisfied : ConditionalDecision.NotModified;
        var caseMismatch = RepresentationMetadata.WithStrongETag(first.ToUpperInvariant());

        ConditionalRequestEvaluator.Evaluate(request, earlyMatch).Should().Be(expected);
        ConditionalRequestEvaluator.Evaluate(request, lateMatch).Should().Be(expected);
        ConditionalRequestEvaluator.Evaluate(request, caseMismatch).Should().Be(
            useIfMatch ? ConditionalDecision.PreconditionFailed : ConditionalDecision.PreconditionsSatisfied);

        var earlyBytes = long.MaxValue;
        var lateBytes = long.MaxValue;
        for (var sample = 0; sample < 5; sample++)
        {
            earlyBytes = Math.Min(earlyBytes, AllocatedByEvaluation(earlyMatch));
            lateBytes = Math.Min(lateBytes, AllocatedByEvaluation(lateMatch));
        }

        lateBytes.Should().BeLessThanOrEqualTo(earlyBytes);

        long AllocatedByEvaluation(RepresentationMetadata metadata)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < iterations; i++)
                _ = ConditionalRequestEvaluator.Evaluate(request, metadata);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    #endregion

    #region If-Match (Step 1)

    [Fact]
    public void Evaluate_IfMatch_StrongETagMatch_ReturnsProceed()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Headers.IfMatch = "\"abc123\"";
        var metadata = RepresentationMetadata.WithStrongETag("abc123");

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionsSatisfied);
    }

    [Fact]
    public void Evaluate_IfMatch_StrongETagMismatch_ReturnsPreconditionFailed()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Headers.IfMatch = "\"abc123\"";
        var metadata = RepresentationMetadata.WithStrongETag("different");

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionFailed);
    }

    [Fact]
    public void Evaluate_IfMatch_Wildcard_ReturnsProceed()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Headers.IfMatch = "*";
        var metadata = RepresentationMetadata.WithStrongETag("abc123");

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionsSatisfied);
    }

    [Fact]
    public void Evaluate_IfMatch_WeakETagInHeader_ReturnsPreconditionFailed()
    {
        // Strong comparison excludes weak tags per RFC 9110 §13.1.1
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Headers.IfMatch = "W/\"abc123\"";
        var metadata = RepresentationMetadata.WithStrongETag("abc123");

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionFailed);
    }

    [Fact]
    public void Evaluate_IfMatch_NoResourceETag_ReturnsPreconditionFailed()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Headers.IfMatch = "\"abc123\"";
        var metadata = RepresentationMetadata.Create().Build();

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionFailed);
    }

    [Fact]
    public void Evaluate_IfMatch_WeakResourceETag_ReturnsPreconditionFailed()
    {
        // Resource has a weak ETag — strong comparison requires strong ETag
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Headers.IfMatch = "\"abc123\"";
        var metadata = RepresentationMetadata.Create()
            .SetWeakETag("abc123")
            .Build();

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionFailed);
    }

    [Fact]
    public void Evaluate_IfMatch_WildcardWithNoETag_ReturnsProceed()
    {
        // RFC 9110 §13.1.1: "*" matches any current entity — no ETag needed
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Put;
        context.Request.Headers.IfMatch = "*";
        var metadata = RepresentationMetadata.Create().Build();

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionsSatisfied);
    }

    #endregion

    #region If-Unmodified-Since (Step 2)

    [Fact]
    public void Evaluate_IfUnmodifiedSince_LastModifiedBefore_ReturnsProceed()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Put;
        var threshold = new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.Zero);
        context.Request.GetTypedHeaders().IfUnmodifiedSince = threshold;
        var metadata = RepresentationMetadata.Create()
            .SetLastModified(threshold.AddHours(-1))
            .Build();

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionsSatisfied);
    }

    [Fact]
    public void Evaluate_IfUnmodifiedSince_LastModifiedAfter_ReturnsPreconditionFailed()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Put;
        var threshold = new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.Zero);
        context.Request.GetTypedHeaders().IfUnmodifiedSince = threshold;
        var metadata = RepresentationMetadata.Create()
            .SetLastModified(threshold.AddHours(1))
            .Build();

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionFailed);
    }

    [Fact]
    public void Evaluate_IfUnmodifiedSince_IgnoredWhenIfMatchPresent()
    {
        // If-Match takes precedence; If-Unmodified-Since is skipped
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Put;
        context.Request.Headers.IfMatch = "\"abc123\"";
        var threshold = new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.Zero);
        context.Request.GetTypedHeaders().IfUnmodifiedSince = threshold;
        var metadata = RepresentationMetadata.Create()
            .SetStrongETag("abc123")
            .SetLastModified(threshold.AddHours(1)) // Would fail If-Unmodified-Since
            .Build();

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionsSatisfied, "If-Match matched, so If-Unmodified-Since is skipped");
    }

    #endregion

    #region If-None-Match (Step 3) — GET/HEAD

    [Fact]
    public void Evaluate_IfNoneMatch_GetMatch_ReturnsNotModified()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Headers["If-None-Match"] = "\"abc123\"";
        var metadata = RepresentationMetadata.WithStrongETag("abc123");

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.NotModified);
    }

    [Fact]
    public void Evaluate_IfNoneMatch_HeadMatch_ReturnsNotModified()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Head;
        context.Request.Headers["If-None-Match"] = "\"abc123\"";
        var metadata = RepresentationMetadata.WithStrongETag("abc123");

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.NotModified);
    }

    [Fact]
    public void Evaluate_IfNoneMatch_GetNoMatch_ReturnsProceed()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Headers["If-None-Match"] = "\"other\"";
        var metadata = RepresentationMetadata.WithStrongETag("abc123");

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionsSatisfied);
    }

    [Fact]
    public void Evaluate_IfNoneMatch_GetWildcard_ReturnsNotModified()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Headers["If-None-Match"] = "*";
        var metadata = RepresentationMetadata.WithStrongETag("abc123");

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.NotModified);
    }

    #endregion

    #region If-None-Match (Step 3) — unsafe methods

    [Fact]
    public void Evaluate_IfNoneMatch_PutMatch_ReturnsPreconditionFailed()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Put;
        context.Request.Headers["If-None-Match"] = "\"abc123\"";
        var metadata = RepresentationMetadata.WithStrongETag("abc123");

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionFailed);
    }

    [Fact]
    public void Evaluate_IfNoneMatch_PutWildcard_ReturnsPreconditionFailed()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Put;
        context.Request.Headers["If-None-Match"] = "*";
        var metadata = RepresentationMetadata.WithStrongETag("abc123");

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionFailed);
    }

    [Fact]
    public void Evaluate_IfNoneMatch_WildcardWithNoETag_ReturnsNotModifiedForGet()
    {
        // RFC 9110 §13.1.2: "*" matches any current entity — no ETag needed
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Headers["If-None-Match"] = "*";
        var metadata = RepresentationMetadata.Create().Build();

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.NotModified);
    }

    [Fact]
    public void Evaluate_IfNoneMatch_WildcardWithNoETag_ReturnsPreconditionFailedForPut()
    {
        // RFC 9110 §13.1.2: "*" matches any current entity — no ETag needed
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Put;
        context.Request.Headers["If-None-Match"] = "*";
        var metadata = RepresentationMetadata.Create().Build();

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionFailed);
    }

    #endregion

    #region If-Modified-Since (Step 4)

    [Fact]
    public void Evaluate_IfModifiedSince_NotModified_ReturnsNotModified()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        var threshold = new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.Zero);
        context.Request.GetTypedHeaders().IfModifiedSince = threshold;
        var metadata = RepresentationMetadata.Create()
            .SetLastModified(threshold.AddHours(-1))
            .Build();

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.NotModified);
    }

    [Fact]
    public void Evaluate_IfModifiedSince_Modified_ReturnsProceed()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        var threshold = new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.Zero);
        context.Request.GetTypedHeaders().IfModifiedSince = threshold;
        var metadata = RepresentationMetadata.Create()
            .SetLastModified(threshold.AddHours(1))
            .Build();

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionsSatisfied);
    }

    [Fact]
    public void Evaluate_IfModifiedSince_IgnoredWhenIfNoneMatchPresent()
    {
        // If-None-Match takes precedence; If-Modified-Since is skipped
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Headers["If-None-Match"] = "\"other\"";
        var threshold = new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.Zero);
        context.Request.GetTypedHeaders().IfModifiedSince = threshold;
        var metadata = RepresentationMetadata.Create()
            .SetStrongETag("abc123")
            .SetLastModified(threshold.AddHours(-1)) // Would match If-Modified-Since (→ 304)
            .Build();

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionsSatisfied, "If-None-Match didn't match, so result is Proceed regardless of If-Modified-Since");
    }

    [Fact]
    public void Evaluate_IfModifiedSince_IgnoredForPut()
    {
        // If-Modified-Since only applies to GET/HEAD
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Put;
        var threshold = new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.Zero);
        context.Request.GetTypedHeaders().IfModifiedSince = threshold;
        var metadata = RepresentationMetadata.Create()
            .SetLastModified(threshold.AddHours(-1))
            .Build();

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionsSatisfied, "If-Modified-Since is ignored for unsafe methods");
    }

    #endregion

    #region Precedence

    [Fact]
    public void Evaluate_IfMatch_TakesPrecedence_OverIfUnmodifiedSince()
    {
        // If-Match succeeds but If-Unmodified-Since would fail — should Proceed
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Put;
        context.Request.Headers.IfMatch = "\"abc123\"";
        var threshold = new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.Zero);
        context.Request.GetTypedHeaders().IfUnmodifiedSince = threshold;
        var metadata = RepresentationMetadata.Create()
            .SetStrongETag("abc123")
            .SetLastModified(threshold.AddHours(1))
            .Build();

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionsSatisfied);
    }

    [Fact]
    public void Evaluate_IfNoneMatch_TakesPrecedence_OverIfModifiedSince()
    {
        // If-None-Match has no match but If-Modified-Since would return 304
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Headers["If-None-Match"] = "\"other\"";
        var threshold = new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.Zero);
        context.Request.GetTypedHeaders().IfModifiedSince = threshold;
        var metadata = RepresentationMetadata.Create()
            .SetStrongETag("abc123")
            .SetLastModified(threshold.AddHours(-1))
            .Build();

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata);

        decision.Should().Be(ConditionalDecision.PreconditionsSatisfied, "If-None-Match no-match overrides If-Modified-Since");
    }

    #endregion

    #region Failed kind reporting

    [Fact]
    public void Evaluate_IfMatch_mismatch_reports_IfMatch_failed_kind()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Put;
        context.Request.Headers.IfMatch = "\"abc123\"";
        var metadata = RepresentationMetadata.WithStrongETag("different");

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata, out var kind);

        decision.Should().Be(ConditionalDecision.PreconditionFailed);
        kind.Should().Be(PreconditionKind.IfMatch);
    }

    [Fact]
    public void Evaluate_IfUnmodifiedSince_failure_reports_IfUnmodifiedSince_failed_kind()
    {
        // Regression: callers that previously assumed PreconditionFailed implied If-Match
        // need the actual failing kind so 412 ProblemDetails reports the right header.
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        var when = new DateTimeOffset(2024, 6, 1, 12, 0, 0, TimeSpan.Zero);
        context.Request.GetTypedHeaders().IfUnmodifiedSince = when.AddDays(-1);
        var metadata = RepresentationMetadata.Create().SetLastModified(when).Build();

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata, out var kind);

        decision.Should().Be(ConditionalDecision.PreconditionFailed);
        kind.Should().Be(PreconditionKind.IfUnmodifiedSince);
    }

    [Fact]
    public void Evaluate_IfNoneMatch_failure_on_unsafe_method_reports_IfNoneMatch_failed_kind()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Headers.IfNoneMatch = "\"abc123\"";
        var metadata = RepresentationMetadata.WithStrongETag("abc123");

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata, out var kind);

        decision.Should().Be(ConditionalDecision.PreconditionFailed);
        kind.Should().Be(PreconditionKind.IfNoneMatch);
    }

    [Fact]
    public void Evaluate_NotModified_does_not_report_failed_kind()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Headers.IfNoneMatch = "\"abc123\"";
        var metadata = RepresentationMetadata.WithStrongETag("abc123");

        var decision = ConditionalRequestEvaluator.Evaluate(context.Request, metadata, out var kind);

        decision.Should().Be(ConditionalDecision.NotModified);
        kind.Should().BeNull();
    }

    #endregion

    #region QUERY (RFC 10008: conditional requests behave as for GET)

    [Fact]
    public void Evaluate_IfNoneMatch_QueryMatch_ReturnsNotModified()
    {
        var request = new DefaultHttpContext().Request;
        request.Method = HttpMethods.Query;
        request.Headers[HeaderNames.IfNoneMatch] = "\"abc123\"";

        var decision = ConditionalRequestEvaluator.Evaluate(request, RepresentationMetadata.WithStrongETag("abc123"));

        decision.Should().Be(ConditionalDecision.NotModified);
    }

    [Fact]
    public void Evaluate_IfModifiedSince_QueryNotModified_ReturnsNotModified()
    {
        var lastModified = new DateTimeOffset(2026, 1, 15, 10, 30, 0, TimeSpan.Zero);
        var request = new DefaultHttpContext().Request;
        request.Method = HttpMethods.Query;
        request.Headers[HeaderNames.IfModifiedSince] = lastModified.ToString("R");
        var metadata = RepresentationMetadata.Create().SetLastModified(lastModified).Build();

        var decision = ConditionalRequestEvaluator.Evaluate(request, metadata);

        decision.Should().Be(ConditionalDecision.NotModified);
    }

    #endregion
}