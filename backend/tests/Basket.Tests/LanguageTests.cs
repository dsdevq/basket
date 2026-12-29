using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Basket.Api.Data;
using Basket.Api.Language;
using Basket.Tests.Support;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Basket.Tests;

/// <summary>
/// Typed words, in any language, become Shelf products. The core folds and splits; a language pack
/// supplies the words. Invented products and public grocery words only.
/// </summary>
public sealed class LanguageTests : IClassFixture<BasketFactory>
{
    private readonly BasketFactory _factory;

    public LanguageTests(BasketFactory factory) => _factory = factory;

    private static readonly LanguagePack English = LanguagePacks.Find("en")!;
    private static readonly LanguagePack Ukrainian = LanguagePacks.Find("uk")!;

    private static Candidate Product(string name, params string[] aliases) => new(Guid.NewGuid(), name, aliases);

    // ---- folding ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Crème", "creme")]
    [InlineData("М'ясо", "мясо")]
    [InlineData("м’ясо", "мясо")]
    [InlineData("ЯЙЦЯ", "яйця")]
    [InlineData("ї", "ї")]
    [InlineData("моло\u0301ко", "молоко")]
    [InlineData("café", "cafe")]
    [InlineData("ｍｉｌｋ", "milk")]
    [InlineData("  Whole   MILK ", "whole milk")]
    [InlineData("free-range eggs", "free range eggs")]
    [InlineData("Сир (твердий)", "сир твердий")]
    public void Folding_ignores_case_accents_apostrophes_and_unicode_forms(string typed, string folded) =>
        TextFold.Fold(typed).Should().Be(folded);

    [Fact]
    public void Folding_keeps_the_marks_that_change_a_word_in_scripts_that_use_them()
    {
        TextFold.Fold("दूध").Should().NotBe(TextFold.Fold("दध"));
        TextFold.Fold("दूध").Should().Be("दूध");
    }

    // ---- amount, count, note -----------------------------------------------------------------------------------

    [Fact]
    public void An_amount_goes_to_the_note_and_a_count_to_the_quantity_in_english_and_in_a_pack()
    {
        var packs = new[] { English, Ukrainian };

        var kg = Interpreter.Interpret("potatoes 2 kg", packs, []);
        var kgUk = Interpreter.Interpret("картопля 2 кг", packs, []);
        var pcs = Interpreter.Interpret("eggs 3 pcs", packs, []);
        var pcsUk = Interpreter.Interpret("яйця 2 шт", packs, []);
        var pack = Interpreter.Interpret("2 пачки", packs, []);

        (kg.Text, kg.Quantity, kg.Note).Should().Be(("potatoes", null, "2 kg"));
        (kgUk.Text, kgUk.Quantity, kgUk.Note).Should().Be(("картопля", null, "2 кг"));
        (pcs.Text, pcs.Quantity, pcs.Note).Should().Be(("eggs", 3, null));
        (pcsUk.Text, pcsUk.Quantity, pcsUk.Note).Should().Be(("яйця", 2, null));
        pack.Quantity.Should().Be(2);
    }

    [Fact]
    public void Units_of_a_pack_that_is_off_are_just_words()
    {
        var read = Interpreter.Interpret("яйця 2 шт", [English], []);

        read.Quantity.Should().BeNull();
        read.Text.Should().Be("яйця 2 шт");
    }

    [Fact]
    public void A_line_with_nothing_to_take_out_stays_exactly_as_typed()
    {
        Interpreter.Interpret("Milk 2%, semi-skimmed", [English], []).Text.Should().Be("Milk 2%, semi-skimmed");
    }

    // ---- matching ---------------------------------------------------------------------------------------------

    [Fact]
    public void A_pack_word_in_another_form_likely_means_the_one_product_that_fits()
    {
        var eggs = Product("Free Range Eggs");
        var milk = Product("Whole Milk");

        var read = Interpreter.Interpret("Молоком", [English, Ukrainian], [eggs, milk]);

        read.Matches.Should().ContainSingle().Which.Should().Be(new ProductMatch(milk.ProductId, "Whole Milk", MatchKind.Likely));
    }

    [Fact]
    public void Several_products_that_fit_equally_are_offered_but_never_asked_about()
    {
        var free = Product("Free Range Eggs");
        var quail = Product("Quail Eggs");

        var read = Interpreter.Interpret("яйця", [English, Ukrainian], [free, quail]);

        read.Matches.Should().HaveCount(2).And.OnlyContain(m => m.Kind == MatchKind.Possible);
    }

    [Fact]
    public void A_confirmed_name_is_known_whatever_its_case_apostrophes_or_form()
    {
        var meat = Product("Beef Mince 500g", "М'ясо фарш");

        var read = Interpreter.Interpret("мясо ФАРШ 2 шт", [English, Ukrainian], [meat]);

        read.Matches.Should().ContainSingle().Which.Kind.Should().Be(MatchKind.Known);
        read.Quantity.Should().Be(2);
    }

    [Fact]
    public void Words_that_name_nothing_of_the_product_go_to_the_note_once_it_is_likely()
    {
        var eggs = Product("Free Range Eggs");

        var read = Interpreter.Interpret("яйця organic 2 kg", [English, Ukrainian], [eggs]);

        read.Matches[0].Kind.Should().Be(MatchKind.Likely);
        read.Text.Should().Be("яйця");
        read.Note.Should().Be("2 kg, organic");
    }

    [Fact]
    public void A_pair_turned_down_is_never_offered_again()
    {
        var milk = Product("Whole Milk");

        var read = Interpreter.Interpret("молоко", [English, Ukrainian], [milk], (key, product) => key == "молоко" && product == milk.ProductId);

        read.Matches.Should().BeEmpty();
    }

    [Fact]
    public void A_new_language_is_a_pack_file_and_needs_no_change_to_the_core()
    {
        var french = new LanguagePack(new PackFile
        {
            Id = "fr",
            Name = "French",
            Words = { ["œufs"] = "eggs", ["lait"] = "milk" },
            Counts = ["pièces"],
        });
        var eggs = Product("Free Range Eggs");

        var accented = Interpreter.Interpret("œufs 6 pièces", [English, french], [eggs]);

        accented.Matches.Should().ContainSingle().Which.ProductId.Should().Be(eggs.ProductId);
        accented.Quantity.Should().Be(6);
    }

    [Fact]
    public void A_plural_and_its_singular_meet_whichever_ending_the_pack_lists()
    {
        var apples = Product("Red Apples");
        var sausages = Product("Pork Sausages");

        Interpreter.Interpret("apple", [English], [apples, sausages]).Matches.Should().ContainSingle().Which.ProductId.Should().Be(apples.ProductId);
        Interpreter.Interpret("sausage", [English], [apples, sausages]).Matches.Should().ContainSingle().Which.ProductId.Should().Be(sausages.ProductId);
        Interpreter.Interpret("Apples", [English], [Product("Red Apple")]).Matches.Should().ContainSingle();
    }

    [Fact]
    public void A_pair_turned_down_on_a_punctuated_line_is_never_offered_again()
    {
        var eggs = Product("Free Range Eggs");
        var key = TextFold.Fold("free-range eggs");

        var read = Interpreter.Interpret("free-range eggs", [English], [eggs], (k, product) => k == key && product == eggs.ProductId);

        read.Matches.Should().BeEmpty();
    }

    // ---- on the list ------------------------------------------------------------------------------------------

    private async Task<(HttpClient Owner, Guid Milk, Guid Eggs)> SeedAsync(params string[] packs)
    {
        var (owner, _) = await _factory.OwnerAsync();
        var ids = await _factory.WithDb(async db =>
        {
            await db.ListItems.ExecuteDeleteAsync();
            await db.Trips.ExecuteDeleteAsync();
            await db.Products.ExecuteDeleteAsync();
            await db.HouseholdSettings.ExecuteDeleteAsync();
            var by = await db.Users.Select(u => u.Id).FirstAsync();
            var milk = new Product { Id = Guid.NewGuid(), Name = "Whole Milk", AddedAt = DateTimeOffset.UtcNow, AddedByUserId = by };
            var eggs = new Product { Id = Guid.NewGuid(), Name = "Free Range Eggs", AddedAt = DateTimeOffset.UtcNow, AddedByUserId = by };
            db.Products.AddRange(milk, eggs);
            await db.SaveChangesAsync();
            return (milk.Id, eggs.Id);
        });
        if (packs.Length > 0)
        {
            (await owner.PutAsJsonAsync("/api/household-settings", new { packs })).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        return (owner, ids.Item1, ids.Item2);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    [Fact]
    public async Task The_household_starts_with_english_and_turns_a_pack_on_by_setting()
    {
        var (owner, _, _) = await SeedAsync();

        var before = await owner.GetFromJsonAsync<JsonElement>("/api/household-settings");
        var put = await ReadAsync(await owner.PutAsJsonAsync("/api/household-settings", new { packs = new[] { "en", "uk" } }));
        var unknown = await owner.PutAsJsonAsync("/api/household-settings", new { packs = new[] { "xx" } });

        before.GetProperty("packs").EnumerateArray().Where(p => p.GetProperty("enabled").GetBoolean()).Select(p => p.GetProperty("id").GetString())
            .Should().Equal("en");
        put.GetProperty("packs").EnumerateArray().Where(p => p.GetProperty("enabled").GetBoolean()).Select(p => p.GetProperty("id").GetString())
            .Should().BeEquivalentTo("en", "uk");
        unknown.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Only_the_owner_reads_or_changes_the_household_settings_and_a_pack_goes_back_off()
    {
        var (owner, _, _) = await SeedAsync("en", "uk");
        var (member, _) = await _factory.MemberAsync();

        (await member.GetAsync("/api/household-settings")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await member.PutAsJsonAsync("/api/household-settings", new { packs = new[] { "en" } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var back = await ReadAsync(await owner.PutAsJsonAsync("/api/household-settings", new { packs = new[] { "en" } }));

        back.GetProperty("packs").EnumerateArray().Where(p => p.GetProperty("enabled").GetBoolean()).Select(p => p.GetProperty("id").GetString())
            .Should().Equal("en");
    }

    [Fact]
    public async Task A_no_on_a_punctuated_line_sticks_across_loads()
    {
        var (owner, _, eggs) = await SeedAsync("en", "uk");
        await owner.PostAsJsonAsync("/api/list/items", new { text = "free-range eggs" });
        var before = (await owner.GetFromJsonAsync<JsonElement>("/api/list")).GetProperty("items")[0].GetProperty("suggestion");

        await owner.PostAsJsonAsync("/api/alias-proposals/reject", new { text = "free-range eggs", productId = eggs });
        var after = (await owner.GetFromJsonAsync<JsonElement>("/api/list")).GetProperty("items")[0].GetProperty("suggestion");

        before.GetProperty("productId").GetGuid().Should().Be(eggs);
        after.ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_typed_line_with_a_count_and_an_amount_lands_with_a_quantity_and_a_note()
    {
        var (owner, _, _) = await SeedAsync("en", "uk");

        var response = await owner.PostAsJsonAsync("/api/list/items", new { text = "банани 3 шт 1 кг" });
        var line = await ReadAsync(response);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        line.GetProperty("text").GetString().Should().Be("банани");
        line.GetProperty("quantity").GetInt32().Should().Be(3);
        line.GetProperty("note").GetString().Should().Be("1 кг");
    }

    [Fact]
    public async Task A_likely_line_asks_and_yes_links_it_and_saves_the_words_as_a_name_so_the_next_one_links_on_add()
    {
        var (owner, milk, _) = await SeedAsync("en", "uk");
        var added = await ReadAsync(await owner.PostAsJsonAsync("/api/list/items", new { text = "молоко" }));
        var id = added.GetProperty("id").GetGuid();

        added.GetProperty("productId").ValueKind.Should().Be(JsonValueKind.Null);
        added.GetProperty("suggestion").GetProperty("name").GetString().Should().Be("Whole Milk");

        var linked = await owner.PutAsJsonAsync($"/api/list/items/{id}/product", new { productId = milk, remember = true });
        linked.StatusCode.Should().Be(HttpStatusCode.OK);
        var next = await ReadAsync(await owner.PostAsJsonAsync("/api/list/items", new { text = "Молоко" }));

        next.GetProperty("id").GetGuid().Should().Be(id);
        next.GetProperty("productId").GetGuid().Should().Be(milk);
    }

    [Fact]
    public async Task No_keeps_the_line_as_typed_and_the_question_does_not_come_back()
    {
        var (owner, milk, _) = await SeedAsync("en", "uk");
        await owner.PostAsJsonAsync("/api/list/items", new { text = "молоко" });

        var rejected = await owner.PostAsJsonAsync("/api/alias-proposals/reject", new { text = "молоко", productId = milk });
        var list = await owner.GetFromJsonAsync<JsonElement>("/api/list");

        rejected.IsSuccessStatusCode.Should().BeTrue();
        var line = list.GetProperty("items").EnumerateArray().Single();
        line.GetProperty("text").GetString().Should().Be("молоко");
        line.TryGetProperty("suggestion", out var suggestion).Should().BeTrue();
        suggestion.ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task With_the_pack_off_a_typed_word_is_asked_about_nothing()
    {
        var (owner, _, _) = await SeedAsync();

        var line = await ReadAsync(await owner.PostAsJsonAsync("/api/list/items", new { text = "молоко" }));

        line.GetProperty("suggestion").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task The_composer_reads_a_line_while_it_is_typed()
    {
        var (owner, milk, _) = await SeedAsync("en", "uk");

        var read = await owner.GetFromJsonAsync<JsonElement>("/api/list/interpret?text=" + Uri.EscapeDataString("молоко 2 шт"));

        read.GetProperty("text").GetString().Should().Be("молоко");
        read.GetProperty("quantity").GetInt32().Should().Be(2);
        read.GetProperty("matches")[0].GetProperty("productId").GetGuid().Should().Be(milk);
        read.GetProperty("matches")[0].GetProperty("kind").GetString().Should().Be("likely");
    }

    [Fact]
    public void A_line_has_one_key_wherever_it_is_read_with_a_number_beside_letters_or_an_emoji()
    {
        var soda = Product("Lemonade 1.5L", "7UP");

        var read = Interpreter.Interpret("7up 2 pcs", [English], [soda]);

        TextFold.Key("7up").Should().Be("7 up");
        TextFold.Key("🥚 Free-range eggs").Should().Be("free range eggs");
        read.Matches.Should().ContainSingle().Which.Kind.Should().Be(MatchKind.Known);
        read.Quantity.Should().Be(2);
    }

    [Fact]
    public async Task A_no_on_a_line_with_a_number_beside_letters_sticks_across_loads()
    {
        var (owner, _, _) = await SeedAsync("en");
        var soda = await _factory.WithDb(async db =>
        {
            var by = await db.Users.Select(u => u.Id).FirstAsync();
            var product = new Product { Id = Guid.NewGuid(), Name = "7UP Lemonade", AddedAt = DateTimeOffset.UtcNow, AddedByUserId = by };
            db.Products.Add(product);
            await db.SaveChangesAsync();
            return product.Id;
        });
        await owner.PostAsJsonAsync("/api/list/items", new { text = "7up" });
        var before = (await owner.GetFromJsonAsync<JsonElement>("/api/list")).GetProperty("items")[0].GetProperty("suggestion");

        await owner.PostAsJsonAsync("/api/alias-proposals/reject", new { text = "7up", productId = soda });
        var after = (await owner.GetFromJsonAsync<JsonElement>("/api/list")).GetProperty("items")[0].GetProperty("suggestion");

        before.GetProperty("productId").GetGuid().Should().Be(soda);
        after.ValueKind.Should().Be(JsonValueKind.Null);
    }

    private async Task SeedOldKeysAsync(Guid milk, Guid eggs)
    {
        await _factory.WithDb(async db =>
        {
            var by = await db.Users.Select(u => u.Id).FirstAsync();
            db.ProductAliases.Add(new ProductAlias { Id = Guid.NewGuid(), ProductId = milk, Text = "Free-range Milk", NormalizedText = "free-range milk", AddedAt = DateTimeOffset.UtcNow, AddedByUserId = by });
            db.AliasRejections.Add(new AliasRejection { Id = Guid.NewGuid(), ProductId = eggs, NormalizedText = "free-range eggs" });
            await db.SaveChangesAsync();
            return 0;
        });
    }

    [Fact]
    public async Task Reading_names_saved_under_an_older_key_rewrites_none_of_them()
    {
        var (owner, milk, eggs) = await SeedAsync("en");
        await SeedOldKeysAsync(milk, eggs);

        var line = await ReadAsync(await owner.PostAsJsonAsync("/api/list/items", new { text = "Free-Range milk 2 pcs" }));
        var stored = await _factory.WithDb(db => db.ProductAliases.Select(a => a.NormalizedText).ToListAsync());

        line.GetProperty("productId").GetGuid().Should().Be(milk);
        stored.Should().Equal("free-range milk");
    }

    [Fact]
    public async Task A_pair_turned_down_under_an_older_key_is_not_asked_again_and_the_same_words_cannot_be_saved_twice()
    {
        var (owner, milk, eggs) = await SeedAsync("en");
        await SeedOldKeysAsync(milk, eggs);

        await owner.PostAsJsonAsync("/api/list/items", new { text = "free-range eggs" });
        var suggestion = (await owner.GetFromJsonAsync<JsonElement>("/api/list")).GetProperty("items")[0].GetProperty("suggestion");
        var again = await owner.PostAsJsonAsync($"/api/products/{eggs}/aliases", new { text = "Free range MILK" });

        suggestion.ValueKind.Should().Be(JsonValueKind.Null);
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_no_on_a_line_that_kept_its_amount_turns_down_the_words_the_matcher_read()
    {
        var (owner, milk, _) = await SeedAsync();
        await owner.PostAsJsonAsync("/api/list/items", new { text = "молоко 2 л" });
        (await owner.PutAsJsonAsync("/api/household-settings", new { packs = new[] { "en", "uk" } })).EnsureSuccessStatusCode();

        var asked = (await owner.GetFromJsonAsync<JsonElement>("/api/list")).GetProperty("items")[0].GetProperty("suggestion");
        await owner.PostAsJsonAsync("/api/alias-proposals/reject", new { text = asked.GetProperty("words").GetString(), productId = milk });
        var after = (await owner.GetFromJsonAsync<JsonElement>("/api/list")).GetProperty("items")[0].GetProperty("suggestion");

        asked.GetProperty("words").GetString().Should().Be("молоко");
        after.ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_no_on_a_line_that_kept_a_word_naming_nothing_of_the_product_does_not_turn_down_the_plain_word()
    {
        var (owner, _, _) = await SeedAsync();
        var bread = await _factory.WithDb(async db =>
        {
            var by = await db.Users.Select(u => u.Id).FirstAsync();
            var product = new Product { Id = Guid.NewGuid(), Name = "Bread", AddedAt = DateTimeOffset.UtcNow, AddedByUserId = by };
            db.Products.Add(product);
            await db.SaveChangesAsync();
            return product.Id;
        });
        await owner.PostAsJsonAsync("/api/list/items", new { text = "хліб чорний" });
        (await owner.PutAsJsonAsync("/api/household-settings", new { packs = new[] { "en", "uk" } })).EnsureSuccessStatusCode();

        var asked = (await owner.GetFromJsonAsync<JsonElement>("/api/list")).GetProperty("items")[0].GetProperty("suggestion");
        await owner.PostAsJsonAsync("/api/alias-proposals/reject", new { text = asked.GetProperty("words").GetString(), productId = bread });
        var after = (await owner.GetFromJsonAsync<JsonElement>("/api/list")).GetProperty("items")[0].GetProperty("suggestion");
        await owner.PostAsJsonAsync("/api/list/items", new { text = "хліб" });
        var plain = (await owner.GetFromJsonAsync<JsonElement>("/api/list")).GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("text").GetString() == "хліб").GetProperty("suggestion");

        asked.GetProperty("words").GetString().Should().Be("хліб чорний");
        after.ValueKind.Should().Be(JsonValueKind.Null);
        plain.GetProperty("productId").GetGuid().Should().Be(bread);
    }

    [Fact]
    public async Task Yes_on_a_punctuated_line_saves_it_as_typed()
    {
        var (owner, milk, _) = await SeedAsync();
        var added = await ReadAsync(await owner.PostAsJsonAsync("/api/list/items", new { text = "Молоко (свіже)" }));
        (await owner.PutAsJsonAsync("/api/household-settings", new { packs = new[] { "en", "uk" } })).EnsureSuccessStatusCode();

        var linked = await owner.PutAsJsonAsync($"/api/list/items/{added.GetProperty("id").GetGuid()}/product", new { productId = milk, remember = true });
        var saved = await _factory.WithDb(db => db.ProductAliases.Select(a => a.Text).ToListAsync());

        linked.StatusCode.Should().Be(HttpStatusCode.OK);
        saved.Should().Equal("Молоко (свіже)");
    }

    [Fact]
    public async Task A_name_too_long_once_its_digits_are_split_from_letters_is_refused_not_a_server_error()
    {
        var (owner, milk, _) = await SeedAsync();
        var text = new string('a', 78) + "2l";

        var alias = await owner.PostAsJsonAsync($"/api/products/{milk}/aliases", new { text });
        var reject = await owner.PostAsJsonAsync("/api/alias-proposals/reject", new { text, productId = milk });

        alias.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        reject.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
