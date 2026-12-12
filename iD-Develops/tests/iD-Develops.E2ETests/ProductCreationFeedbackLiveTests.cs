using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;

namespace iD_Develops.E2ETests;

public sealed class ProductCreationFeedbackLiveTests : DiagnosticPageTest
{
    [Theory]
    [InlineData(390)]
    [InlineData(1440)]
    public async Task ProductCreationReplaysCreateOneDraftAndEditUsesExistingPanelFeedback(int width)
    {
        await Page.SetViewportSizeAsync(width, 900);
        await Page.RouteAsync("https://fonts.googleapis.com/**", route => route.FulfillAsync(new() { ContentType = "text/css", Body = "" }));
        await using var account = await CatalogBrowsingFixture.CreateAsync(administrator: true);
        await BrowserLogin.SignInAsync(Page, account.User.Email!, account.Password, "/products", Page.Locator("[data-product-list-tabs]"));
        var requestId = await Page.Locator("[data-product-creation-request]").First.InputValueAsync();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{account.User.Id}\0{Guid.Parse(requestId):N}")));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<IRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var browserPosts = 0;
        await Page.RouteAsync("**/products?handler=Create", async route =>
        {
            browserPosts++;
            started.TrySetResult(route.Request);
            await release.Task;
            await route.ContinueAsync();
        });
        Task? click = null;
        try
        {
            await Expect(Page.Locator("script[src*='workflow-feedback.js']")).ToHaveAttributeAsync("data-cookieconsent", "ignore");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Create product", Exact = true }).ClickAsync();
            var form = Page.Locator("#productTemplateModal form").Filter(new() { Has = Page.Locator("input[name='templateKey'][value='standard']") });
            var observation = await WorkflowFeedbackProbe.SubmissionAsync(Page);
            click = form.GetByRole(AriaRole.Button).ClickAsync();
            var request = await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var state = await observation.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("true", state.GetProperty("busy").GetString());
            Assert.Equal(1, state.GetProperty("spinnerCount").GetInt32());
            Assert.True(state.GetProperty("groupDisabled").GetBoolean());
            Assert.True(state.GetProperty("siblingPrevented").GetBoolean());

            // Replay the same authenticated, antiforgery-protected intent through two
            // independent server requests while the original browser POST is pending.
            var replies = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Context.APIRequest.PostAsync(request.Url, new()
            {
                Data = request.PostData,
                Headers = new Dictionary<string, string> { ["Content-Type"] = "application/x-www-form-urlencoded" },
                MaxRedirects = 0
            })));
            Assert.All(replies, reply => Assert.Equal(302, reply.Status));
            Assert.Equal(replies[0].Headers["location"], replies[1].Headers["location"]);
            release.TrySetResult();
            await click;
            Assert.EndsWith(replies[0].Headers["location"], Page.Url, StringComparison.Ordinal);
            await using (var db = LocalTestApplication.CreateDbContext())
                Assert.Equal(1, await db.CatalogProducts.CountAsync(product => product.CreationRequestKey == key));
            Assert.Equal(1, browserPosts);

            await Page.GoBackAsync(new() { WaitUntil = WaitUntilState.DOMContentLoaded });
            await Expect(Page.Locator("[data-product-list-tabs]")).ToBeVisibleAsync();
            await Expect(Page.Locator("[data-product-creation-request]").First).Not.ToHaveValueAsync(requestId);
            await Expect(Page.Locator("[data-portal-page-content]")).ToBeVisibleAsync();
            if (!await Page.Locator("#productTemplateModal").IsVisibleAsync())
                await Page.GetByRole(AriaRole.Button, new() { Name = "Create product", Exact = true }).ClickAsync();
            await Expect(Page.Locator("#productTemplateModal form").First.GetByRole(AriaRole.Button)).ToBeEnabledAsync();
            await Page.GetByRole(AriaRole.Button, new() { Name = "Close", Exact = true }).ClickAsync();

            var editUrl = $"{LocalTestApplication.PortalBaseUrl}/products/{account.Standard.Slug}/edit";
            var openRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await Page.RouteAsync(editUrl, async route => { await openRelease.Task; await route.ContinueAsync(); });
            var openObservation = await WorkflowFeedbackProbe.NavigationAsync(Page);
            var edit = Page.Locator($"[data-product-list-panel]:not([hidden]) [data-product-id='{account.Standard.Id}']").GetByRole(AriaRole.Link, new() { Name = "Edit", Exact = true });
            var opening = edit.ClickAsync();
            try
            {
                var progress = await openObservation.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal($"Loading {account.Standard.Name}...", progress.GetProperty("text").GetString());
                Assert.True(progress.GetProperty("spinnerVisible").GetBoolean());
                Assert.True(progress.GetProperty("contentHidden").GetBoolean());
                Assert.True(progress.GetProperty("duplicatePrevented").GetBoolean());
                if (width >= 992) Assert.True(progress.GetProperty("sidebarVisible").GetBoolean());
                openRelease.TrySetResult();
                await opening;
                await Expect(Page).ToHaveURLAsync(editUrl);
            }
            finally { openRelease.TrySetResult(); await opening; }
        }
        finally
        {
            release.TrySetResult();
            if (click != null) await click;
            await using var cleanup = LocalTestApplication.CreateDbContext();
            await cleanup.CatalogProducts.Where(product => product.CreationRequestKey == key).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task PublicFeedbackConsentPolicyRemainsUnchanged()
    {
        await Page.GotoAsync($"{LocalTestApplication.PublicBaseUrl}/en-us/contact", new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        Assert.Null(await Page.Locator("script[src*='workflow-feedback.js']").GetAttributeAsync("data-cookieconsent"));
    }
}
