using System.Globalization;
using System.Text.Json.Nodes;

namespace Nova.Desktop;

internal sealed record GenerationMetrics(int OutputTokens, double TokensPerSecond, bool IsEstimated)
{
    public string DisplayText =>
        $"{(IsEstimated ? "≈ " : "")}{OutputTokens.ToString("N0", CultureInfo.CurrentCulture)} tokens · " +
        $"{TokensPerSecond.ToString("0.0", CultureInfo.CurrentCulture)} tok/s";

    public static GenerationMetrics? FromResponse(JsonObject response, string output, TimeSpan elapsed)
    {
        var timings = response["timings"] as JsonObject;
        var tokenCount = ReadInt(response["usage"]?["completion_tokens"])
                         ?? ReadInt(timings?["predicted_n"]);
        var rate = ReadDouble(timings?["predicted_per_second"]);
        var estimated = false;

        if (tokenCount is null)
        {
            if (string.IsNullOrWhiteSpace(output))
                return null;

            tokenCount = Math.Max(1, (int)Math.Ceiling(output.Trim().Length / 4d));
            estimated = true;
        }

        if (rate is null or <= 0)
        {
            if (elapsed <= TimeSpan.Zero)
                return null;

            rate = tokenCount.Value / elapsed.TotalSeconds;
            estimated = true;
        }

        return new GenerationMetrics(tokenCount.Value, rate.Value, estimated);
    }

    private static int? ReadInt(JsonNode? node)
    {
        if (node is not JsonValue value)
            return null;
        if (value.TryGetValue<int>(out var intValue))
            return intValue;
        if (value.TryGetValue<long>(out var longValue) && longValue is >= 0 and <= int.MaxValue)
            return (int)longValue;
        return null;
    }

    private static double? ReadDouble(JsonNode? node)
    {
        if (node is not JsonValue value)
            return null;
        if (value.TryGetValue<double>(out var doubleValue))
            return doubleValue;
        if (value.TryGetValue<int>(out var intValue))
            return intValue;
        if (value.TryGetValue<long>(out var longValue))
            return longValue;
        return null;
    }
}
