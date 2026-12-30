using System.Security.Claims;
using Basket.Api.Data;
using Basket.Api.Lists;
using Basket.Api.Prices;
using Basket.Api.Settings;
using Microsoft.EntityFrameworkCore;

namespace Basket.Api.Receipts;

public sealed record ReceiptReaderResponse(string Id, string Name);

public sealed record ReceiptShopResponse(string Slug, string Name);

/// <summary>Who can read a receipt and for which shops: no readers when the install has no key, so the History offers nothing to tap.</summary>
public sealed record ReceiptReadersResponse(IReadOnlyList<ReceiptReaderResponse> Readers, IReadOnlyList<ReceiptShopResponse> Shops);

/// <summary>What a read found, for the person to correct: nothing is saved by it. <see cref="Date"/> is <c>yyyy-MM-dd</c> or null.</summary>
public sealed record ReceiptReadResponse(IReadOnlyList<ReceiptLineBody> Lines, decimal? Total, string? Date);

public sealed record ReceiptLineBody(string? Name, decimal Quantity, decimal Price);

/// <summary>The receipt as the person confirmed it. <see cref="Date"/> is <c>yyyy-MM-dd</c>; null means today. A <see cref="Total"/> left out is the sum of the lines.</summary>
public sealed record SaveReceiptRequest(string? Shop, string? Date, decimal? Total, IReadOnlyList<ReceiptLineBody>? Lines);

/// <summary>
/// A receipt photo becomes a trip. <c>GET /api/receipts/readers</c> lists the readers and the shops that take receipts;
/// <c>POST /api/receipts/read?shop=&amp;reader=</c> takes the photo as the request body and answers the lines it read, saving nothing;
/// <c>POST /api/receipts</c> files what the person checked. The model runs only on that tap, under a day's cap, and the person confirms
/// every line before anything is saved. The photo is read from the request into memory and dropped with it.
/// </summary>
public static class ReceiptEndpoints
{
    /// <summary>A guard against a runaway client; a till receipt is far shorter.</summary>
    public const int MaxLines = 150;

    private static readonly HashSet<string> MediaTypes = new(StringComparer.OrdinalIgnoreCase) { "image/jpeg", "image/png", "image/webp", "image/gif" };

    public static void MapReceiptEndpoints(this IEndpointRouteBuilder api)
    {
        var receipts = api.MapGroup("/receipts");
        receipts.MapGet("/readers", Readers);
        receipts.MapPost("/read", Read);
        receipts.MapPost("/", Save);
    }

    private static async Task<IResult> Readers(IEnumerable<IReceiptReader> readers, AppDbContext db, CancellationToken ct) =>
        Results.Ok(new ReceiptReadersResponse(
            readers.Select(r => new ReceiptReaderResponse(r.Id, r.Name)).ToList(),
            await ShopsAsync(db, ct)));

    /// <summary>The shops with the receipts role that the household has on.</summary>
    private static async Task<IReadOnlyList<ReceiptShopResponse>> ShopsAsync(AppDbContext db, CancellationToken ct)
    {
        var chosen = await HouseholdSettings.ChosenShopsAsync(db, ct);
        return RegionRegistry.Active.Shops
            .Where(s => s.Has(ShopRoles.Receipts) && chosen.Contains(s.Store))
            .Select(s => new ReceiptShopResponse(s.Store.Slug(), s.DisplayName))
            .ToList();
    }

    private static async Task<IResult> Read(
        string? shop,
        string? reader,
        HttpRequest request,
        IEnumerable<IReceiptReader> readers,
        AppDbContext db,
        Microsoft.Extensions.Options.IOptions<ReceiptOptions> settings,
        TimeProvider clock,
        ILogger<ReceiptReadCall> log,
        CancellationToken ct)
    {
        var chosen = readers.FirstOrDefault(r => string.Equals(r.Id, reader, StringComparison.OrdinalIgnoreCase));
        if (chosen is null)
        {
            return Results.Json(new { error = "reader_unavailable", message = "Reading receipts is not set up on this basket." }, statusCode: 503);
        }

        if (!await ShopTakesReceiptsAsync(db, shop, ct))
        {
            return Results.Json(new { error = "shop_unknown", message = "Choose a shop that takes receipts." }, statusCode: 400);
        }

        var options = settings.Value;
        var mediaType = request.ContentType?.Split(';')[0].Trim();
        if (mediaType is null || !MediaTypes.Contains(mediaType))
        {
            return Results.Json(new { error = "photo_unsupported", message = "Send a JPEG, PNG, WebP or GIF photo." }, statusCode: 415);
        }

        var bytes = await ReadBodyAsync(request, options.MaxImageBytes, ct);
        if (bytes is null)
        {
            return Results.Json(new { error = "photo_too_large", message = "That photo is too large." }, statusCode: 413);
        }

        if (bytes.Length == 0)
        {
            return Results.Json(new { error = "photo_missing", message = "Send a photo of the receipt." }, statusCode: 400);
        }

        var now = clock.GetUtcNow();
        var startOfDay = RegionRegistry.Active.StartOfDay(RegionRegistry.Active.DayOf(now));
        if (await db.ReceiptReadCalls.CountAsync(c => c.At >= startOfDay, ct) >= options.DailyCap)
        {
            return Results.Json(new { error = "receipt_cap", message = "Reading receipts has reached today's limit. Try again tomorrow." }, statusCode: 429);
        }

        ReceiptReading reading;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            limit.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
            try
            {
                reading = await chosen.ReadAsync(new ReceiptImage(bytes, mediaType), limit.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return Results.Json(new { error = "receipt_timeout", message = "Reading the receipt took too long. Try again." }, statusCode: 504);
            }
            catch (ReceiptReadException ex)
            {
                log.LogWarning(ex, "Receipt read failed: {Reason}", ex.Message);
                return Results.Json(new { error = "receipt_failed", message = "The receipt could not be read. Try again later." }, statusCode: 502);
            }
        }

        // Counted whatever the answer was: the tokens were spent. Only the counts are kept, never a word of the receipt.
        if (reading.Usage is { } usage)
        {
            log.LogInformation("Receipt read used {InputTokens} input and {OutputTokens} output tokens on {Model}", usage.InputTokens, usage.OutputTokens, usage.Model);
            db.ReceiptReadCalls.Add(new ReceiptReadCall { Id = Guid.NewGuid(), At = now, Model = usage.Model, InputTokens = usage.InputTokens, OutputTokens = usage.OutputTokens });
            await db.SaveChangesAsync(ct);
        }

        var lines = reading.Lines
            .Select(l => (Name: ReceiptScrub.ReadName(l.Name), l.Quantity, l.Price))
            .Where(l => l.Name is not null)
            .Take(MaxLines)
            .Select(l => new ReceiptLineBody(l.Name, l.Quantity, l.Price))
            .ToList();
        return Results.Ok(new ReceiptReadResponse(lines, reading.Total, reading.Date?.ToString("yyyy-MM-dd")));
    }

    /// <summary>The body in memory, or null when it is longer than <paramref name="max"/>. It is never written to disk.</summary>
    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, int max, CancellationToken ct)
    {
        if (request.ContentLength > max)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > max)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static async Task<bool> ShopTakesReceiptsAsync(AppDbContext db, string? shop, CancellationToken ct) =>
        Stores.TryParse(shop, out var store)
        && RegionRegistry.Active.Shop(store) is { } definition
        && definition.Has(ShopRoles.Receipts)
        && (await HouseholdSettings.ChosenShopsAsync(db, ct)).Contains(store);

    private static async Task<IResult> Save(
        SaveReceiptRequest request,
        ClaimsPrincipal principal,
        AppDbContext db,
        TimeProvider clock,
        CancellationToken ct)
    {
        if (!Stores.TryParse(request.Shop, out var store) || !await ShopTakesReceiptsAsync(db, request.Shop, ct))
        {
            return Results.Json(new { error = "shop_unknown", message = "Choose a shop that takes receipts." }, statusCode: 400);
        }

        var region = RegionRegistry.Active;
        var today = region.DayOf(clock.GetUtcNow());
        var day = today;
        if (request.Date is not null
            && (!DateOnly.TryParseExact(request.Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out day)
                || day > today || day < today.AddYears(-2)))
        {
            return Results.Json(new { error = "date_invalid", message = "Give the receipt's date, no later than today." }, statusCode: 400);
        }

        if (request.Total is { } total && (total < 0 || total >= 100_000_000m))
        {
            return Results.Json(new { error = "total_invalid", message = "The total is not a price." }, statusCode: 400);
        }

        var lines = new List<(string Name, decimal Quantity, decimal Price)>();
        foreach (var line in request.Lines ?? [])
        {
            var name = ReceiptScrub.Numbers(UserNames.Clean(line.Name, Product.MaxNameLength));
            if (name is null)
            {
                continue;
            }

            if (line.Quantity <= 0 || line.Quantity >= 10_000m || line.Price <= 0 || line.Price >= 100_000_000m)
            {
                return Results.Json(new { error = "line_invalid", message = $"“{name}” needs a quantity and a price above zero." }, statusCode: 400);
            }

            lines.Add((name, line.Quantity, Math.Round(line.Price, 2)));
        }

        if (lines.Count == 0 || lines.Count > MaxLines)
        {
            return Results.Json(new { error = "lines_required", message = $"A receipt has between 1 and {MaxLines} lines." }, statusCode: 400);
        }

        var userId = Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var shelf = await ReceiptMatcher.ShelfAsync(db, ct);
        var facts = ReceiptMatcher.FactsOf(shelf, await ProductAliases.TextsAsync(db, null, ct));

        // Noon of the receipt's day here, so the day is the receipt's whatever the zone's offset.
        var closedAt = region.StartOfDay(day).AddHours(12);
        var trip = new Trip { Id = Guid.NewGuid(), ClosedAt = closedAt, Source = TripSources.ReceiptPhoto, Total = Math.Round(request.Total ?? lines.Sum(l => l.Price), 2) };
        var items = new List<TripItem>();
        var paid = new Dictionary<Guid, (decimal Price, bool IsWeight)>();
        foreach (var (name, quantity, price) in lines)
        {
            var product = ReceiptMatcher.Match(name, facts);
            items.Add(new TripItem
            {
                Id = Guid.NewGuid(),
                TripId = trip.Id,
                Text = name,
                CheckedAt = closedAt,
                CheckedByUserId = userId,
                ProductId = product,
                Store = product is null ? null : store,
                BoughtStore = store,
                Price = price,
            });

            if (product is { } id)
            {
                // A fractional quantity is a weighed line: its kilogram price is the last price paid.
                var weighed = quantity != decimal.Truncate(quantity);
                paid[id] = (Math.Min(Math.Round(price / quantity, 2), 99_999_999m), weighed);
            }
        }

        var productIds = paid.Keys.ToList();
        var sameDay = await db.PaidPrices.Where(p => p.Store == store && p.PaidOn == day && productIds.Contains(p.ProductId)).ToDictionaryAsync(p => p.ProductId, ct);
        foreach (var (productId, (price, isWeight)) in paid)
        {
            if (sameDay.TryGetValue(productId, out var existing))
            {
                existing.Price = price;
                existing.IsWeight = isWeight;
                existing.PaidAt = closedAt;
            }
            else
            {
                db.PaidPrices.Add(new PaidPrice { Id = Guid.NewGuid(), ProductId = productId, Store = store, PaidOn = day, Price = price, IsWeight = isWeight, PaidAt = closedAt });
            }
        }

        db.Trips.Add(trip);
        db.TripItems.AddRange(items);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        var created = (await TripEndpoints.Load(db, [trip], ct)).Single();
        return Results.Created($"/api/trips/{trip.Id}", created);
    }
}

public static class ReceiptRegistration
{
    /// <summary>The named HTTP client the model reader goes through; a test answers at its handler.</summary>
    public const string ClientName = "receipt-model";

    /// <summary>Registers the model reader only when <c>Anthropic:ApiKey</c> is set: an install without a key has no reader and the History offers none.</summary>
    public static IServiceCollection AddReceipts(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ReceiptOptions>(configuration.GetSection(ReceiptOptions.Section));
        var key = configuration["Anthropic:ApiKey"];
        if (!string.IsNullOrWhiteSpace(key))
        {
            var options = configuration.GetSection(ReceiptOptions.Section).Get<ReceiptOptions>() ?? new ReceiptOptions();
            services.AddHttpClient(ClientName, client =>
            {
                client.BaseAddress = new Uri(options.ApiBase.TrimEnd('/') + "/");
                client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds + 5);
                client.DefaultRequestHeaders.Add("x-api-key", key);
                client.DefaultRequestHeaders.Add("anthropic-version", "2023-06-01");
            });
            services.AddTransient<IReceiptReader>(sp => new ClaudeReceiptReader(sp.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName), options));
        }

        return services;
    }
}
