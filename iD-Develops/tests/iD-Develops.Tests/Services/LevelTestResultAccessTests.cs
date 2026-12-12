using System.Security.Claims;
using Record = iD_Develops.Models.Record;
using iD_Develops.Configuration;
using iD_Develops.Data;
using iD_Develops.Models;
using iD_Develops.Pages.Examination;
using iD_Develops.Services;
using iD_Develops.Tests.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace iD_Develops.Tests.Services;

public sealed class LevelTestResultAccessTests
{
    private static readonly IDataProtectionProvider Protection = new EphemeralDataProtectionProvider();
    private static readonly IApplicationUrlService Urls = new ApplicationUrlService(Options.Create(new ApplicationUrlOptions
    { PublicBaseUrl = "https://public.example.test", PortalBaseUrl = "https://portal.example.test" }));
    private static ClaimsPrincipal Principal(string? id = null) => new(id == null ? new ClaimsIdentity() :
        new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id), new Claim(ClaimTypes.Role, "Student")], "Test"));
    private static LevelTestResultAccessService Service(ApplicationDbContext db, SiteMode mode = SiteMode.Full)
        => new(db, Protection, new SiteAccessPolicy(Options.Create(new SiteAccessOptions { SiteMode = mode })));
    private static async Task<(Record Record, ApplicationUser User)> Seed(ApplicationDbContext db)
    {
        var user = new ApplicationUser { Id = "learner", UserName = "learner@example.test", Email = "learner@example.test", EmailConfirmed = true };
        db.Users.Add(user);
        var record = new Record
        {
            Exam = new Exam { Name = "Private answers", IntroductionPrimaryLanguage = "Instructions", PublicSlug = "level-test", CreatedByUserId = user.Id },
            ExamStatus = ExamStatus.Completed,
            LevelTestResultAccess = LevelTestResultAccess.VerifiedAccount,
            StartDateTime = DateTime.UtcNow
        };
        db.Records.Add(record);
        await db.SaveChangesAsync();
        return (record, user);
    }

    [Fact]
    public async Task AnonymousAndUnconfirmedAccountsCannotClaimEvenWithTheEmailLink()
    {
        using var factory = new SqliteTestDbFactory();
        await using var db = factory.CreateDbContext();
        var (record, user) = await Seed(db);
        var service = Service(db);
        var token = LevelTestResultAccessService.CreateToken(Protection, record.Id, user.Email!);
        Assert.Equal(LevelTestResultAccessState.SignIn, await service.ResolveAsync(record, Principal(), token));
        Assert.False(await service.ClaimAsync(record, Principal(), token));
        user.EmailConfirmed = false;
        await db.SaveChangesAsync();
        Assert.Equal(LevelTestResultAccessState.ConfirmEmail, await service.ResolveAsync(record, Principal(user.Id), token));
        Assert.False(await service.ClaimAsync(record, Principal(user.Id), token));
        Assert.Null((await db.Records.AsNoTracking().SingleAsync()).UserId);
    }

    [Theory]
    [InlineData("other@example.test")]
    [InlineData("")]
    public async Task AnEnteredEmailOrSignedInWrongAccountIsInsufficient(string recipient)
    {
        using var factory = new SqliteTestDbFactory();
        await using var db = factory.CreateDbContext();
        var (record, user) = await Seed(db);
        var service = Service(db);
        var token = LevelTestResultAccessService.CreateToken(Protection, record.Id, recipient);
        Assert.Equal(LevelTestResultAccessState.WrongAccount, await service.ResolveAsync(record, Principal(user.Id), token));
        Assert.False(await service.ClaimAsync(record, Principal(user.Id), token));
        Assert.Null((await db.Records.AsNoTracking().SingleAsync()).UserId);
    }

    [Fact]
    public async Task ExplicitVerifiedClaimIsIdempotentAndOwnerCanReturnWithoutTheEmailToken()
    {
        using var factory = new SqliteTestDbFactory();
        await using var db = factory.CreateDbContext();
        var (record, user) = await Seed(db);
        var service = Service(db);
        var token = LevelTestResultAccessService.CreateToken(Protection, record.Id, " LEARNER@EXAMPLE.TEST ");
        Assert.Equal(LevelTestResultAccessState.Claim, await service.ResolveAsync(record, Principal(user.Id), token));
        Assert.Null((await db.Records.AsNoTracking().SingleAsync()).UserId); // GET-like access never mutates.
        Assert.True(await service.ClaimAsync(record, Principal(user.Id), token));
        Assert.True(await service.ClaimAsync(record, Principal(user.Id), token));
        var saved = await db.Records.AsNoTracking().SingleAsync();
        Assert.Equal(user.Id, saved.UserId);
        Assert.Equal(LevelTestResultAccessState.Allowed, await service.ResolveAsync(saved, Principal(user.Id), null));
        db.Users.Add(new ApplicationUser { Id = "another-user", Email = "other@example.test", EmailConfirmed = true });
        await db.SaveChangesAsync();
        Assert.Equal(LevelTestResultAccessState.WrongAccount, await service.ResolveAsync(saved, Principal("another-user"), token));
    }

    [Fact]
    public async Task StaleCompetingClaimCannotOverwriteTheWinner()
    {
        using var factory = new SqliteTestDbFactory();
        await using var db = factory.CreateDbContext();
        var (record, user) = await Seed(db);
        var other = new ApplicationUser { Id = "second", Email = "second@example.test", EmailConfirmed = true };
        db.Users.Add(other);
        await db.SaveChangesAsync();
        var stale = await db.Records.AsNoTracking().SingleAsync();
        Assert.True(await Service(db).ClaimAsync(record, Principal(user.Id), LevelTestResultAccessService.CreateToken(Protection, record.Id, user.Email!)));
        await using var competing = factory.CreateDbContext();
        Assert.False(await Service(competing).ClaimAsync(stale, Principal(other.Id), LevelTestResultAccessService.CreateToken(Protection, record.Id, other.Email!)));
        Assert.Equal(user.Id, (await competing.Records.AsNoTracking().SingleAsync()).UserId);
    }

    [Theory]
    [InlineData(SiteMode.Full)]
    [InlineData(SiteMode.Marketing)]
    public async Task LegacyAndMarketingPolicySurvivesModeChangesWithoutChangingAssociation(SiteMode mode)
    {
        using var factory = new SqliteTestDbFactory();
        await using var db = factory.CreateDbContext();
        var (record, user) = await Seed(db);
        record.LevelTestResultAccess = LevelTestResultAccess.EmailLink;
        record.UserId = user.Id;
        await db.SaveChangesAsync();
        var service = Service(db, mode);
        var token = LevelTestResultAccessService.CreateToken(Protection, record.Id, user.Email!);
        Assert.Equal(LevelTestResultAccessState.Allowed, await service.ResolveAsync(record, Principal(), token));
        Assert.Equal(LevelTestResultAccessState.Unavailable, await service.ResolveAsync(record, Principal(user.Id), null));
        Assert.False(await service.ClaimAsync(record, Principal(user.Id), token));
        Assert.Equal(user.Id, (await db.Records.AsNoTracking().SingleAsync()).UserId);
    }

    [Fact]
    public async Task FullPolicyCannotBeDowngradedByMarketingModeAndCreatesNoAccounts()
    {
        using var factory = new SqliteTestDbFactory();
        await using var db = factory.CreateDbContext();
        var (record, user) = await Seed(db);
        var token = LevelTestResultAccessService.CreateToken(Protection, record.Id, user.Email!);
        Assert.Equal(LevelTestResultAccessState.AccountsUnavailable, await Service(db, SiteMode.Marketing).ResolveAsync(record, Principal(user.Id), token));
        Assert.False(await Service(db, SiteMode.Marketing).ClaimAsync(record, Principal(user.Id), token));
        Assert.Equal(LevelTestResultAccessState.Claim, await Service(db).ResolveAsync(record, Principal(user.Id), token));
        Assert.Single(await db.Users.ToListAsync());
    }

    [Fact]
    public async Task TokensCannotBeForgedOrMovedToAnotherRecord()
    {
        using var factory = new SqliteTestDbFactory();
        await using var db = factory.CreateDbContext();
        var (record, user) = await Seed(db);
        var service = Service(db);
        var token = LevelTestResultAccessService.CreateToken(Protection, record.Id, user.Email!);
        Assert.Null(service.Recipient(Guid.NewGuid(), token));
        Assert.Null(service.Recipient(record.Id, "malformed"));
        Assert.Null(service.Recipient(record.Id, token[..^5]));
        Assert.False(await service.ClaimAsync(record, Principal(user.Id), "malformed"));
    }

    [Theory]
    [InlineData(ExamStatus.InProgress, false)]
    [InlineData(ExamStatus.Cancelled, false)]
    [InlineData(ExamStatus.Completed, true)]
    public async Task UnfinishedOrDeletedRecordsCannotBeClaimed(ExamStatus status, bool deleted)
    {
        using var factory = new SqliteTestDbFactory();
        await using var db = factory.CreateDbContext();
        var (record, user) = await Seed(db);
        record.ExamStatus = status;
        record.IsDeleted = deleted;
        await db.SaveChangesAsync();
        Assert.False(await Service(db).ClaimAsync(record, Principal(user.Id), LevelTestResultAccessService.CreateToken(Protection, record.Id, user.Email!)));
    }

    [Fact]
    public async Task PublicFullResultRedirectsToPortalAndCannotBeClaimedByPublicPost()
    {
        using var factory = new SqliteTestDbFactory();
        await using var db = factory.CreateDbContext();
        var (record, user) = await Seed(db);
        var page = Page(db, record, user, portal: false);
        var redirect = Assert.IsType<RedirectResult>(await page.OnGetAsync(default));
        Assert.StartsWith(Urls.PortalBaseUrl + "/exams/level-test-results/", redirect.Url);
        Assert.Null(page.Summary);
        Assert.Empty(page.Questions);
        Assert.IsType<BadRequestResult>(await page.OnPostClaimAsync(default));
        Assert.Null((await db.Records.AsNoTracking().SingleAsync()).UserId);
    }

    [Fact]
    public async Task PortalGetShowsClaimWithoutAnswersAndPostClaimsThenDropsToken()
    {
        using var factory = new SqliteTestDbFactory();
        await using var db = factory.CreateDbContext();
        var (record, user) = await Seed(db);
        var page = Page(db, record, user, portal: true);
        Assert.IsType<PageResult>(await page.OnGetAsync(default));
        Assert.Equal(LevelTestResultAccessState.Claim, page.AccountAccessState);
        Assert.Null(page.Summary);
        Assert.Empty(page.Questions);
        Assert.Equal("no-referrer", page.Response.Headers["Referrer-Policy"]);
        var result = Assert.IsType<RedirectToPageResult>(await page.OnPostClaimAsync(default));
        Assert.Single(result.RouteValues!);
        Assert.Equal(record.Id, result.RouteValues["recordId"]);
        Assert.Equal(user.Id, (await db.Records.AsNoTracking().SingleAsync()).UserId);
    }

    private static ResultsModel Page(ApplicationDbContext db, Record record, ApplicationUser user, bool portal)
    {
        var service = Service(db);
        ResultsModel page = portal ? new iD_Develops.Pages.Portal.Exams.LevelTestResultModel(db, new ExamVersionService(db), null!, null!, Protection, new Localizer(), service, Urls)
            : new ResultsModel(db, new ExamVersionService(db), null!, null!, Protection, new Localizer(), service, Urls);
        page.RecordId = record.Id;
        page.Token = LevelTestResultAccessService.CreateToken(Protection, record.Id, user.Email!);
        page.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext { User = Principal(user.Id) },
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        };
        return page;
    }

    private sealed class Localizer : IStringLocalizer<ResultsModel>
    {
        public LocalizedString this[string name] => new(name, name);
        public LocalizedString this[string name, params object[] arguments] => this[name];
        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => [];
    }
}
