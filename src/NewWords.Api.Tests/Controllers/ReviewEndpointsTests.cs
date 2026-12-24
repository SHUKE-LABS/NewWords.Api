using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using NewWords.Api.Controllers;
using NewWords.Api.Exceptions;
using NewWords.Api.Services;
using NewWords.Api.Services.interfaces;
using NewWords.Api.Tests.Services;
using Xunit;

namespace NewWords.Api.Tests.Controllers;

/// <summary>
/// The review contract over HTTP: routes, binding, JSON names and errors, with real services.
/// The clock starts at 2026-12-25 10:00 UTC.
/// </summary>
public sealed class ReviewEndpointsTests : IAsyncLifetime
{
    private const int Today = 20261225;
    private static readonly string[] ReviewFields = ["reviewLevel", "seenCount", "nextDueDate", "lastGradedDate"];
    private readonly ReviewTestDatabase _database = new();
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddControllers().AddApplicationPart(typeof(VocabularyController).Assembly);
        builder.Services.AddExceptionHandler<AppExceptionHandler>();
        builder.Services.AddProblemDetails();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICurrentUser, CurrentUser>();
        builder.Services.AddSingleton<IReviewService>(_database.CreateReviewService());
        builder.Services.AddSingleton<IVocabularyService>(_database.CreateVocabularyService());
        builder.Services.AddSingleton(Mock.Of<IQueryHistoryService>());
        builder.Services.AddAuthorization();
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, HeaderAuthHandler>("Test", null);
        _app = builder.Build();
        _app.UseExceptionHandler();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
        _app.Urls.Add("http://127.0.0.1:0");
        await _app.StartAsync();
        _client = new HttpClient { BaseAddress = new Uri(_app.Urls.Single()) };
        _client.DefaultRequestHeaders.Add("X-Test-User", "1");
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        _database.Dispose();
    }

    [Fact]
    public async Task Due_ReturnsTheContractTheClientReads()
    {
        var id = _database.AddUserWord(1, "apple", 20261220, level: 2, seen: 3, graded: 20261213);
        _database.AddUserWord(1, "done", 20261228, graded: Today);
        _database.AddUserWord(2, "not-mine", 20261220);

        var data = await DataOf(await _client.GetAsync("/Vocabulary/Review/Due?localTimezone=UTC"));

        Names(data).Should().BeEquivalentTo("dueTodayCount", "gradedTodayCount", "dailyCap", "items");
        data.GetProperty("dueTodayCount").GetInt32().Should().Be(1);
        data.GetProperty("gradedTodayCount").GetInt32().Should().Be(1);
        data.GetProperty("dailyCap").GetInt32().Should().Be(20);
        var item = data.GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        item.GetProperty("id").GetInt64().Should().Be(id);
        ShouldBeAWord(item, "apple", [2, 3, 20261220, 20261213]);
    }

    [Fact]
    public async Task Due_ItemCountMatchesDueTodayCount_WhenCapped()
    {
        for (var i = 0; i < 25; i++) _database.AddUserWord(1, $"due{i}", Today);

        var data = await DataOf(await _client.GetAsync("/Vocabulary/Review/Due?localTimezone=Pacific/Auckland"));

        data.GetProperty("dueTodayCount").GetInt32().Should().Be(20);
        data.GetProperty("items").GetArrayLength().Should().Be(20);
    }

    [Fact]
    public async Task Grade_ReturnsTheNewState_AndARepeatReturnsTheSame()
    {
        var id = _database.AddUserWord(1, "apple", Today);

        var first = await DataOf(await Grade(id, "got_it"));
        var repeat = await DataOf(await Grade(id, "again"));

        Names(first).Should().BeEquivalentTo(["wordExplanationId", .. ReviewFields]);
        first.GetProperty("wordExplanationId").GetInt64().Should().Be(id);
        ReviewValues(first).Should().Equal(1, 1, 20261228, Today);
        repeat.GetRawText().Should().Be(first.GetRawText());
    }

    [Fact]
    public async Task Grade_AcceptsAWordThatIsNotDue_EvenPastTheDailyCap()
    {
        for (var i = 0; i < 20; i++) _database.AddUserWord(1, $"graded{i}", 20261230, graded: Today);
        var id = _database.AddUserWord(1, "apple", 20270301, level: 4);

        ReviewValues(await DataOf(await Grade(id, "again"))).Should().Equal(2, 1, 20261226, Today);
    }

    [Theory]
    [InlineData("easy", "UTC", "*'again' or 'got_it'*")]
    [InlineData(null, "UTC", "*'again' or 'got_it'*")]
    [InlineData("got_it", "Mars/Olympus", "*Mars/Olympus*")]
    [InlineData("got_it", null, "*localTimezone is required*")]
    public async Task Grade_RejectsBadInput_AndChangesNothing(string? grade, string? timezone, string message)
    {
        var id = _database.AddUserWord(1, "apple", Today);

        await ShouldFail(await Grade(id, grade, timezone), message);

        _database.UserWord(1, id).Should().BeEquivalentTo(new { SeenCount = 0, NextDueDate = Today, LastGradedDate = (int?)null });
    }

    [Fact]
    public async Task Grade_OfAnotherUsersWord_FailsAndLeavesItAlone()
    {
        var id = _database.AddUserWord(2, "apple", Today);

        await ShouldFail(await Grade(id, "got_it"), "User word not found");

        _database.UserWord(2, id).SeenCount.Should().Be(0);
    }

    [Theory]
    [InlineData("?localTimezone=Mars/Olympus", "*Mars/Olympus*")]
    [InlineData("", "*localTimezone is required*")]
    public async Task Due_RejectsABadTimezone(string query, string message) =>
        await ShouldFail(await _client.GetAsync("/Vocabulary/Review/Due" + query), message);

    [Fact]
    public async Task Lookup_IgnoresTheTimezone_AndAddUsesIt()
    {
        _database.AddWord("apple");
        object Request(string timezone) => new
            { wordText = "apple", learningLanguage = "en", explanationLanguage = "zh", localTimezone = timezone };

        var lookup = await DataOf(await _client.PostAsJsonAsync("/Vocabulary/Lookup", Request("Mars/Olympus")));
        await ShouldFail(await _client.PostAsJsonAsync("/Vocabulary/Add", Request("Mars/Olympus")), "*Mars/Olympus*");
        var added = await DataOf(await _client.PostAsJsonAsync("/Vocabulary/Add", Request("Pacific/Kiritimati")));

        lookup.GetProperty("inMyList").GetBoolean().Should().BeFalse();
        lookup.GetProperty("explanation").GetProperty("reviewLevel").ValueKind.Should().Be(JsonValueKind.Null);
        ReviewValues(added).Should().Equal(0, 0, 20261227, null);
    }

    [Theory]
    [InlineData("/Vocabulary/List?pageSize=10&pageNumber=1")]
    [InlineData("/Vocabulary/Memories?localTimezone=UTC")]
    [InlineData("/Vocabulary/MemoriesOn?localTimezone=UTC&yyyyMMdd={0}")]
    public async Task WordLists_KeepTheirFields_AndCarryTheCallersReviewState(string url)
    {
        // Memories still reads the system clock, so the word is added now.
        var now = DateTimeOffset.UtcNow;
        _database.AddUserWord(1, "apple", 20261230, level: 3, seen: 5, graded: 20261216, createdAt: now.ToUnixTimeSeconds());
        _database.AddUserWord(2, "not-mine", 20261230, createdAt: now.ToUnixTimeSeconds());

        var data = await DataOf(await _client.GetAsync(string.Format(url, now.ToString("yyyyMMdd"))));

        var words = data.ValueKind == JsonValueKind.Array ? data : data.GetProperty("dataList");
        var word = words.EnumerateArray().Should().ContainSingle().Subject;
        ShouldBeAWord(word, "apple", [3, 5, 20261230, 20261216]);
        word.GetProperty("createdAt").GetInt64().Should().Be(now.ToUnixTimeSeconds());
    }

    private Task<HttpResponseMessage> Grade(long id, string? grade, string? timezone = "UTC") =>
        _client.PostAsJsonAsync("/Vocabulary/Review/Grade", new { wordExplanationId = id, grade, localTimezone = timezone });

    private static void ShouldBeAWord(JsonElement word, string text, int?[] review)
    {
        Names(word).Should().BeEquivalentTo([
            "id", "wordCollectionId", "wordText", "learningLanguage", "explanationLanguage", "markdownExplanation",
            "speechRanges", "pronunciation", "definitions", "examples", "createdAt", "updatedAt", "providerModelName",
            .. ReviewFields]);
        word.GetProperty("wordText").GetString().Should().Be(text);
        word.GetProperty("markdownExplanation").GetString().Should().Be($"The {text} word.");
        word.GetProperty("speechRanges").GetArrayLength().Should().Be(1);
        word.GetProperty("pronunciation").GetString().Should().Be("/x/");
        word.GetProperty("providerModelName").GetString().Should().Be("old:model");
        ReviewValues(word).Should().Equal(review);
    }

    private static IEnumerable<int?> ReviewValues(JsonElement element) => ReviewFields
        .Select(name => element.GetProperty(name))
        .Select(value => value.ValueKind == JsonValueKind.Null ? (int?)null : value.GetInt32());

    private static IEnumerable<string> Names(JsonElement element) => element.EnumerateObject().Select(p => p.Name);

    private static async Task<JsonElement> DataOf(HttpResponseMessage response)
    {
        var body = await Body(response);
        body.GetProperty("successful").GetBoolean().Should().BeTrue(body.GetRawText());
        return body.GetProperty("data");
    }

    private static async Task ShouldFail(HttpResponseMessage response, string message)
    {
        var body = await Body(response);
        body.GetProperty("successful").GetBoolean().Should().BeFalse();
        body.GetProperty("message").GetString().Should().Match(message);
    }

    private static async Task<JsonElement> Body(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private sealed class HeaderAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, Request.Headers["X-Test-User"].ToString())], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
