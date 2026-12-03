using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Microsoft.Extensions.Time.Testing;
using PantryGo.Web.Domain;
using PantryGo.Web.Services;

namespace PantryGo.Tests;

public class QrPayloadTests
{
    [Fact]
    public void Encode_then_decode_round_trips_including_non_ascii()
    {
        var d = QrPayload.Encode([new("RoomID", "42"), new("Room", "Salle à manger & Co"), new("LocationType", "3")]);
        Assert.DoesNotContain('+', d);
        Assert.DoesNotContain('/', d);
        Assert.DoesNotContain('=', d);
        var back = QrPayload.Decode(d)!;
        Assert.Equal("42", back["RoomID"]);
        Assert.Equal("Salle à manger & Co", back["Room"]);
    }

    [Fact]
    public void Decodes_a_legacy_power_pages_payload()
    {
        // Same shape the Power Automate flow wrote into printed QR codes (standard base64 with padding).
        var legacy = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(
            "BuildingID=1&Building=Tower&FloorID=2&Floor=L3&RoomID=7&Room=Desk%2012&PantryID=3&Pantry=3N&LocationType=1"));
        var p = QrPayload.Decode(legacy)!;
        Assert.Equal("7", p["RoomID"]);
        Assert.Equal("Desk 12", p["Room"]);
    }

    [Fact]
    public void Standard_base64_with_plus_mangled_to_space_still_decodes()
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes("RoomID=7&Room=>>>?");   // produces '+' and '/' in base64
        var b64 = Convert.ToBase64String(bytes);
        Assert.Contains('+', b64);
        Assert.Equal("7", QrPayload.Decode(b64.Replace('+', ' '))!["RoomID"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("!!!not-base64!!!")]
    public void Invalid_payload_returns_null(string? d) => Assert.Null(QrPayload.Decode(d));

    [Fact]
    public void Oversized_payload_is_rejected() => Assert.Null(QrPayload.Decode(new string('A', 5000)));

    [Fact]
    public void D_parameter_takes_precedence_over_plain_query()
    {
        var q = new QueryCollection(new Dictionary<string, StringValues>
        {
            ["d"] = QrPayload.Encode([new("RoomID", "5")]),
            ["RoomID"] = "9",
        });
        Assert.Equal("5", QrPayload.FromRequestQuery(q)["RoomID"]);
    }

    [Fact]
    public void Plain_query_parameters_are_accepted_without_d()
    {
        var q = new QueryCollection(new Dictionary<string, StringValues> { ["RoomID"] = "9", ["evil"] = "x" });
        var p = QrPayload.FromRequestQuery(q);
        Assert.Equal("9", p["RoomID"]);
        Assert.False(p.ContainsKey("evil"));
    }
}

public class OrderStatusRulesTests
{
    [Theory]
    [InlineData(OrderStatus.New, OrderStatus.InProgress, true)]
    [InlineData(OrderStatus.New, OrderStatus.Cancelled, true)]
    [InlineData(OrderStatus.New, OrderStatus.Completed, false)]
    [InlineData(OrderStatus.InProgress, OrderStatus.Completed, true)]
    [InlineData(OrderStatus.InProgress, OrderStatus.Cancelled, true)]
    [InlineData(OrderStatus.InProgress, OrderStatus.New, false)]
    [InlineData(OrderStatus.Completed, OrderStatus.Cancelled, false)]
    [InlineData(OrderStatus.Completed, OrderStatus.InProgress, false)]
    [InlineData(OrderStatus.Cancelled, OrderStatus.New, false)]
    public void Staff_transitions_follow_the_dashboard_rules(OrderStatus from, OrderStatus to, bool allowed) =>
        Assert.Equal(allowed, OrderStatusRules.CanStaffChange(from, to));

    [Fact]
    public void Completed_and_cancelled_are_final()
    {
        Assert.True(OrderStatusRules.IsFinal(OrderStatus.Completed));
        Assert.True(OrderStatusRules.IsFinal(OrderStatus.Cancelled));
        Assert.False(OrderStatusRules.IsFinal(OrderStatus.New));
    }

    [Fact]
    public void Customer_can_cancel_only_while_new()
    {
        Assert.True(OrderStatusRules.CanCustomerCancel(OrderStatus.New));
        Assert.False(OrderStatusRules.CanCustomerCancel(OrderStatus.InProgress));
        Assert.False(OrderStatusRules.CanCustomerCancel(OrderStatus.Completed));
    }

    [Fact]
    public void Status_labels_match_the_source_option_set()
    {
        // Confirmation v2.7 mislabelled 5 as Completed; the Dataverse option set is 1-4.
        Assert.Equal(1, (int)OrderStatus.New);
        Assert.Equal(2, (int)OrderStatus.InProgress);
        Assert.Equal(3, (int)OrderStatus.Completed);
        Assert.Equal(4, (int)OrderStatus.Cancelled);
        Assert.Equal("In Progress", OrderStatus.InProgress.Label());
    }
}

public class ModifierRulesTests
{
    // Ids: sweetener 10-13, level 20-23, milk 30-31
    private static readonly ModifierGroupDto Sweetener = new(1, "Sweetener", true, SelectionType.Single, 1,
        [new(10, "Sugar"), new(11, "Honey"), new(12, "No Sugar"), new(13, "Sweetener")]);
    private static readonly ModifierGroupDto Level = new(2, "Sweetener Level", true, SelectionType.Single, 2,
        [new(20, "None"), new(21, "Low"), new(22, "Medium"), new(23, "High")]);
    private static readonly ModifierGroupDto Milk = new(3, "Milk", false, SelectionType.Single, 3,
        [new(30, "Oat"), new(31, "Full Fat")]);
    private static readonly ModifierGroupDto Extras = new(4, "Extras", false, SelectionType.Multiple, 4,
        [new(40, "Cinnamon"), new(41, "Cardamom")]);

    private static readonly MenuItemDto Tea = new(1, "Karak Tea", null, 1, "Hot", null, [Sweetener, Level, Milk, Extras]);

    private static string? Error(params int[] ids) => ModifierRules.Validate(Tea, ids).Error;

    [Fact] public void Valid_selection_passes() => Assert.Null(Error(10, 22));
    [Fact] public void No_sugar_with_none_passes() => Assert.Null(Error(12, 20));
    [Fact] public void No_sugar_requires_level_none() => Assert.Contains("must be \"None\"", Error(12, 22));
    [Fact] public void Level_none_requires_no_sugar() => Assert.NotNull(Error(10, 20));
    [Fact] public void Required_group_must_be_chosen() => Assert.Contains("Sweetener", Error(22));
    [Fact] public void Single_group_allows_one_choice() => Assert.Contains("only one", Error(10, 11, 22));
    [Fact] public void Optional_group_may_be_skipped() => Assert.Null(Error(10, 21));
    [Fact] public void Multiple_group_allows_several() => Assert.Null(Error(10, 21, 40, 41));
    [Fact] public void Foreign_modifier_is_rejected() => Assert.Contains("no longer available", Error(10, 21, 999));
    [Fact] public void Duplicate_modifier_is_rejected() => Assert.NotNull(Error(10, 10, 21));

    [Fact]
    public void Sweetener_rule_matches_names_case_insensitively()
    {
        var item = Tea with
        {
            Groups = [Sweetener with { Name = "SWEETENER", Modifiers = [new(12, "no sugar"), new(10, "Sugar")] },
                      Level with { Name = "sweetener level", Modifiers = [new(20, "NONE"), new(21, "Low")] }],
        };
        Assert.NotNull(ModifierRules.Validate(item, [12, 21]).Error);
        Assert.Null(ModifierRules.Validate(item, [12, 20]).Error);
    }

    [Fact]
    public void Result_is_ordered_by_group_display_order()
    {
        var (mods, error) = ModifierRules.Validate(Tea, [30, 21, 10]);
        Assert.Null(error);
        Assert.Equal(["Sugar", "Low", "Oat"], mods.Select(m => m.Name));
    }

    [Fact]
    public void Item_without_groups_accepts_no_modifiers()
    {
        var water = new MenuItemDto(2, "Water", null, 1, "Cold", null, []);
        Assert.Null(ModifierRules.Validate(water, []).Error);
        Assert.NotNull(ModifierRules.Validate(water, [10]).Error);
    }
}

public class TimeServiceTests
{
    private static TimeService Create(string zone, DateTimeOffset now) =>
        new(Microsoft.Extensions.Options.Options.Create(new PantryGoOptions { TimeZone = zone }), new FakeTimeProvider(now));

    [Fact]
    public void Today_uses_the_configured_zone()
    {
        // 22:30 UTC on 3 Dec is already 4 Dec in Dubai (UTC+4).
        var t = Create("Asia/Dubai", new DateTimeOffset(2026, 12, 3, 22, 30, 0, TimeSpan.Zero));
        Assert.Equal(new DateOnly(2026, 12, 4), t.Today);
    }

    [Theory]
    [InlineData("Arab Standard Time")]   // Windows ID used in production (Qatar, UTC+3)
    [InlineData("Asia/Qatar")]           // IANA equivalent
    public void Qatar_time_zone_resolves_to_utc_plus_3(string zone)
    {
        // 21:30 UTC on 3 Dec is 00:30 on 4 Dec in Doha.
        var t = Create(zone, new DateTimeOffset(2026, 12, 3, 21, 30, 0, TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromHours(3), t.Zone.GetUtcOffset(DateTime.UtcNow));
        Assert.Equal(new DateOnly(2026, 12, 4), t.Today);
    }

    [Fact]
    public void UtcRange_covers_whole_local_days()
    {
        var t = Create("Asia/Dubai", DateTimeOffset.UtcNow);
        var (start, end) = t.UtcRange(new DateOnly(2026, 12, 4), new DateOnly(2026, 12, 4));
        Assert.Equal(new DateTime(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc), start);
        Assert.Equal(new DateTime(2026, 12, 4, 20, 0, 0, DateTimeKind.Utc), end);
    }

    [Fact]
    public void UtcRange_handles_a_day_with_no_local_midnight()
    {
        // Santiago springs forward at 00:00 -> 01:00 on 6 Sep 2026.
        var t = Create("America/Santiago", DateTimeOffset.UtcNow);
        var (start, end) = t.UtcRange(new DateOnly(2026, 9, 6), new DateOnly(2026, 9, 6));
        Assert.True(end > start);
        Assert.Equal(TimeSpan.FromHours(23), end - start);
    }
}
