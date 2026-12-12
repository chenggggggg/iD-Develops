using System.Net;
using System.Text.RegularExpressions;
using iD_Develops.Models;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;

namespace iD_Develops.E2ETests;

[Trait("SiteMode", "Full")]
public sealed class VerifiedLevelTestResultTests : DiagnosticPageTest
{
    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await Context.RouteAsync("https://consent.cookiebot.com/**", route => route.AbortAsync());
        await Context.RouteAsync("https://fonts.googleapis.com/**", route => route.FulfillAsync(new() { ContentType = "text/css", Body = "" }));
    }

    [Theory]
    [InlineData(320)]
    [InlineData(1440)]
    public async Task OnlyTheVerifiedRecipientCanClaimAndReopenTheHistoricalResult(int width)
    {
        await using var recipient = await CatalogBrowsingFixture.CreateAsync();
        await using var other = await CatalogBrowsingFixture.CreateAsync();
        await using var data = await ExamResultPresentationTests.ResultFixture.CreateAsync();
        await RequireAccountAsync(data);
        await Page.SetViewportSizeAsync(width, 900);
        var publicLink = data.ResultsUrl("nl-nl", email: recipient.User.Email!);
        await Page.GotoAsync(publicLink, new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        var returnPath = QueryHelpers.ParseQuery(new Uri(Page.Url).Query)["ReturnUrl"].ToString();
        Assert.StartsWith($"/exams/level-test-results/{data.Record.Id}", returnPath);
        await Expect(Page.GetByLabel("E-mail")).ToBeVisibleAsync();
        await AssertNoAnswersAsync();
        await BrowserLogin.SignInAsync(Page, other.User.Email!, other.Password, returnPath, Page.Locator("[data-result-account-gate]"));
        await Expect(Page.GetByText("Sign in with the verified email address that received this result link.", new() { Exact = false })).ToBeVisibleAsync();
        await AssertNoAnswersAsync();
        Assert.Null(await OwnerAsync(data.Record.Id));
        var token = QueryHelpers.ParseQuery(new Uri(publicLink).Query)["token"].ToString();
        var antiforgery = await Page.Locator("input[name='__RequestVerificationToken']").First.InputValueAsync();
        var claimUrl = LocalTestApplication.PortalBaseUrl + returnPath + "&handler=Claim";
        var blocked = await Context.APIRequest.PostAsync(claimUrl, new()
        {
            Data = $"RecordId={data.Record.Id}&Token={Uri.EscapeDataString(token)}&__RequestVerificationToken={Uri.EscapeDataString(antiforgery)}",
            Headers = new Dictionary<string, string> { ["Content-Type"] = "application/x-www-form-urlencoded" }
        });
        Assert.Equal(200, blocked.Status);
        Assert.DoesNotContain("data-result-percentage", await blocked.TextAsync());
        Assert.Null(await OwnerAsync(data.Record.Id));
        var missingAntiforgery = await Context.APIRequest.PostAsync(claimUrl, new()
        {
            Data = $"RecordId={data.Record.Id}&Token={Uri.EscapeDataString(token)}",
            Headers = new Dictionary<string, string> { ["Content-Type"] = "application/x-www-form-urlencoded" }
        });
        Assert.Equal(400, missingAntiforgery.Status);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Sign out to switch accounts", Exact = true }).ClickAsync();
        await Expect(Page.GetByLabel("E-mail")).ToBeVisibleAsync();
        await BrowserLogin.SignInAsync(Page, recipient.User.Email!, recipient.Password, returnPath, Page.Locator("[data-result-account-gate]"));
        await AssertNoAnswersAsync();
        Assert.Null(await OwnerAsync(data.Record.Id));
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save and view my result", Exact = true }).ClickAsync();
        await Expect(Page.Locator("[data-result-percentage]")).ToHaveTextAsync("33%");
        Assert.Equal(recipient.User.Id, await OwnerAsync(data.Record.Id));
        Assert.DoesNotContain("token=", Page.Url);
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = data.OriginalName, Exact = true })).ToBeVisibleAsync();
        Assert.True(await Page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        var ownerPath = new Uri(Page.Url).PathAndQuery;
        await Page.ReloadAsync();
        await Expect(Page.Locator("[data-result-percentage]")).ToHaveTextAsync("33%");
        await Context.ClearCookiesAsync();
        await BrowserLogin.SignInAsync(Page, other.User.Email!, other.Password, ownerPath, Page.Locator("[data-result-account-gate]"));
        await AssertNoAnswersAsync();
        Assert.Equal(recipient.User.Id, await OwnerAsync(data.Record.Id));
    }

    [Fact]
    public async Task RegistrationMustConfirmEmailBeforeTheResultCanBeAttached()
    {
        await using var data = await ExamResultPresentationTests.ResultFixture.CreateAsync();
        await RequireAccountAsync(data);
        var email = $"verified-result-{Guid.NewGuid():N}@example.test";
        var directory = Environment.GetEnvironmentVariable("IDDEVELOPS_E2E_FILE_MAIL_DIRECTORY");
        Assert.False(string.IsNullOrWhiteSpace(directory));
        _ = LocalTestApplication.DatabaseConnectionString;
        try
        {
            await Page.GotoAsync(data.ResultsUrl("en-us", email: email), new() { WaitUntil = WaitUntilState.DOMContentLoaded });
            await Page.GetByRole(AriaRole.Link, new() { Name = "Register", Exact = true }).ClickAsync();
            await Page.GetByLabel("First name", new() { Exact = true }).FillAsync("Verified");
            await Page.GetByLabel("Last name", new() { Exact = true }).FillAsync("Learner");
            await Page.GetByLabel("E-mail", new() { Exact = true }).FillAsync(email);
            await Page.GetByLabel("Password", new() { Exact = true }).FillAsync("Result!Password238aA");
            await Page.GetByLabel("Confirm Password", new() { Exact = true }).FillAsync("Result!Password238aA");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Register", Exact = true }).ClickAsync();
            await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Confirm registration", Exact = true })).ToBeVisibleAsync();
            await using (var db = LocalTestApplication.CreateDbContext())
                Assert.False((await db.Users.SingleAsync(user => user.Email == email)).EmailConfirmed);
            Assert.Null(await OwnerAsync(data.Record.Id));
            await AssertNoAnswersAsync();
            var mail = Assert.Single(FileMailTestStore.Matching(directory!, $"To: {email}"));
            var confirmation = Regex.Matches(mail.Body, "href=\"([^\"]+)\"").Select(match => WebUtility.HtmlDecode(match.Groups[1].Value))
                .First(link => link.Contains("/account/confirm-email", StringComparison.Ordinal));
            await Page.GotoAsync(confirmation, new() { WaitUntil = WaitUntilState.DOMContentLoaded });
            await Expect(Page.Locator("[data-result-account-gate]")).ToBeVisibleAsync();
            await AssertNoAnswersAsync();
            Assert.Null(await OwnerAsync(data.Record.Id));
            await Page.GetByRole(AriaRole.Button, new() { Name = "Save and view my result", Exact = true }).ClickAsync();
            await Expect(Page.Locator("[data-result-percentage]")).ToHaveTextAsync("33%");
            await using var confirmed = LocalTestApplication.CreateDbContext();
            var user = await confirmed.Users.SingleAsync(user => user.Email == email);
            Assert.True(user.EmailConfirmed);
            Assert.Equal(user.Id, await OwnerAsync(data.Record.Id));
        }
        finally
        {
            FileMailTestStore.DeleteMatching(directory!, $"To: {email}");
            await using var db = LocalTestApplication.CreateDbContext();
            await db.Records.Where(record => record.Id == data.Record.Id).ExecuteUpdateAsync(update => update.SetProperty(record => record.UserId, (string?)null));
            await db.Users.Where(user => user.Email == email).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task ExistingUnconfirmedSessionStillCannotViewOrClaimTheResult()
    {
        await using var account = await CatalogBrowsingFixture.CreateAsync();
        await using var data = await ExamResultPresentationTests.ResultFixture.CreateAsync();
        await RequireAccountAsync(data);
        await using (var db = LocalTestApplication.CreateDbContext())
            await db.Users.Where(user => user.Id == account.User.Id).ExecuteUpdateAsync(update => update.SetProperty(user => user.EmailConfirmed, false));
        await SiteModeTestSession.AddCustomerCookieAsync(Context, account.User);
        var link = data.ResultsUrl("en-us", email: account.User.Email!);
        await Page.GotoAsync(link, new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        await Expect(Page.GetByText("Confirm your account email, then open this result link again.", new() { Exact = true })).ToBeVisibleAsync();
        await AssertNoAnswersAsync();
        Assert.Null(await OwnerAsync(data.Record.Id));
    }

    private async Task AssertNoAnswersAsync()
    {
        await Expect(Page.Locator("[data-result-percentage]")).ToHaveCountAsync(0);
        await Expect(Page.Locator("#question-review")).ToHaveCountAsync(0);
    }

    private static async Task<string?> OwnerAsync(Guid recordId)
    {
        await using var db = LocalTestApplication.CreateDbContext();
        return await db.Records.Where(record => record.Id == recordId).Select(record => record.UserId).SingleAsync();
    }

    private static async Task RequireAccountAsync(ExamResultPresentationTests.ResultFixture data)
        => await data.Db.Records.Where(record => record.Id == data.Record.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(record => record.LevelTestResultAccess, LevelTestResultAccess.VerifiedAccount));
}

[Trait("SiteMode", "Marketing")]
public sealed class MarketingLevelTestResultPolicyTests : DiagnosticPageTest
{
    [Fact]
    public async Task FullAttemptIsNotDowngradedAndHistoricalMarketingResultStillWorks()
    {
        await Context.RouteAsync("https://consent.cookiebot.com/**", route => route.AbortAsync());
        await using var data = await ExamResultPresentationTests.ResultFixture.CreateAsync();
        await Page.GotoAsync(data.ResultsUrl("en-us"), new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        await Expect(Page.Locator("[data-result-percentage]")).ToHaveTextAsync("33%");
        await data.Db.Records.Where(record => record.Id == data.Record.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(record => record.LevelTestResultAccess, LevelTestResultAccess.VerifiedAccount));
        await Page.ReloadAsync(new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        await Expect(Page.Locator("[data-result-account-gate]")).ToContainTextAsync("Account access is temporarily unavailable");
        await Expect(Page.Locator("[data-result-percentage]")).ToHaveCountAsync(0);
        await Expect(Page.GetByRole(AriaRole.Link, new() { Name = "Register", Exact = true })).ToHaveCountAsync(0);
        await using var db = LocalTestApplication.CreateDbContext();
        var record = await db.Records.AsNoTracking().SingleAsync(record => record.Id == data.Record.Id);
        Assert.Equal(LevelTestResultAccess.VerifiedAccount, record.LevelTestResultAccess);
        Assert.Null(record.UserId);
    }
}
