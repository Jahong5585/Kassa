using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Kasa.Api;

public sealed record AskStoreAssistant(string Question, string? Language);
public sealed record AssistantFact(string Label, string Value);
public sealed record StoreAssistantReply(string Topic, string Answer, DateOnly? From, DateOnly? To,
    IReadOnlyList<AssistantFact> Facts, bool More = false, string? Report = null,
    Guid? RegisterId = null, Guid? CashierId = null, string? SupplierCode = null);

internal sealed record AssistantPlan(string? Topic, DateOnly? From, DateOnly? To, string? Cashier,
    string? Register, string? Supplier, string? Product, string? Clarification, string? GroupBy, bool? Compare);

internal sealed class StoreAssistant(HttpClient client, IConfiguration configuration)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<AssistantPlan> Interpret(string question, bool uzbek, DateOnly today, CancellationToken ct)
    {
        var openRouter = ProcurementExplainer.UsesOpenRouter(configuration);
        var key = configuration[openRouter ? "OPENROUTER_API_KEY" : "GROQ_API_KEY"]?.Trim();
        if (!configuration.GetValue<bool>("Ai:AssistantEnabled") || string.IsNullOrEmpty(key))
            throw new PosError(503, "store_assistant_disabled");

        var messages = new[]
        {
            new { role = "system", content = FormattableString.Invariant($"""
                Classify the store employee's question. The local date is {today:yyyy-MM-dd}.
                Return a JSON object only with properties topic, from, to, cashier, register, supplier, product, clarification, groupBy, compare.
                Topics: sales (sales, returns, payments), finance (profit/expenses), stock (availability),
                expiry (expiry in next seven days), debt (supplier debt), replenishment (suggested seven-day quantities),
                shifts (closed shifts, cash discrepancies, unusual return counts), clarify (unsupported or ambiguous).
                Use YYYY-MM-DD for periods, today for unspecified sales, finance or shifts dates.
                Respect explicit date ranges and relative dates. Set groupBy to "register" or "cashier" for a sales breakdown,
                otherwise null. Set compare to true if the employee asks why profit changed or asks how it compares to the preceding period. Put literal names from the question in cashier,
                register, supplier or product. Use null where unspecified. For clarify use a short helpful follow-up
                in {(uzbek ? "Uzbek Latin" : "Russian")}. Do not return estimates, store records, amounts, credentials, code or commands.
                """) },
            new { role = "user", content = question }
        };
        object body = openRouter
            ? new { model = "openrouter/free", messages, max_tokens = 1200, reasoning = new { effort = "low", exclude = true } }
            : new { model = "openai/gpt-oss-20b", messages, max_completion_tokens = 900, reasoning_effort = "low",
                response_format = new { type = "json_object" } };
        using var request = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (openRouter)
        {
            request.Headers.TryAddWithoutValidation("HTTP-Referer", configuration["Ai:OpenRouterReferer"] ?? "https://kassa.qr-space.uz");
            request.Headers.TryAddWithoutValidation("X-Title", configuration["Ai:OpenRouterTitle"] ?? "Kassa Minimarket");
        }

        try
        {
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                throw new PosError(503, "store_assistant_unavailable");
            using var completion = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: ct);
            var content = completion?.RootElement.GetProperty("choices")[0].GetProperty("message")
                .GetProperty("content").GetString()?.Trim();
            if (content?.StartsWith("```json", StringComparison.OrdinalIgnoreCase) is true && content.EndsWith("```", StringComparison.Ordinal))
                content = content[7..^3].Trim();
            if (content is null || content.Length > 4000)
                throw new PosError(503, "store_assistant_unavailable");
            var plan = JsonSerializer.Deserialize<AssistantPlan>(content, Json);
            if (plan?.Topic is not ("sales" or "finance" or "stock" or "expiry" or "debt" or "replenishment" or "shifts" or "clarify"))
                throw new PosError(503, "store_assistant_unavailable");
            return plan;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new PosError(503, "store_assistant_timeout");
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or InvalidOperationException or
            KeyNotFoundException or IndexOutOfRangeException or NotSupportedException)
        {
            throw new PosError(503, "store_assistant_unavailable");
        }
    }
}
