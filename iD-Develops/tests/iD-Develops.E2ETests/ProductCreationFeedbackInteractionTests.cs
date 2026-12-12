using Microsoft.Playwright;

namespace iD_Develops.E2ETests;

public sealed class ProductCreationFeedbackInteractionTests : DiagnosticPageTest
{
    private const string Origin = "http://product-feedback.localhost";
    private const string Html = """
        <!doctype html><html><head><link rel="stylesheet" href="/tailwind.css"></head><body class="flex">
        <aside class="w-32 shrink-0" data-test-sidebar>Portal</aside>
        <main class="relative min-h-screen flex-1"><div data-portal-page-content>
          <h1>Products</h1><a href="/products/example" data-navigation-label="Example product">Edit</a>
          <section data-submit-feedback-group>
            <button type="button">Close</button>
            <form method="post" action="/create" data-submit-feedback>
              <input type="hidden" name="templateKey" value="standard">
              <input type="hidden" name="creationRequestId" value="2d6696d7-17cd-4bf9-a377-19ee1289d910" data-product-creation-request>
              <button type="submit"><span data-submit-idle>Standard</span><span data-submit-pending hidden>Creating Standard...</span></button>
            </form>
            <form method="post" action="/create" data-submit-feedback>
              <input type="hidden" name="templateKey" value="booking">
              <input type="hidden" name="creationRequestId" value="2d6696d7-17cd-4bf9-a377-19ee1289d910" data-product-creation-request>
              <button type="submit"><span data-submit-idle>Booking</span><span data-submit-pending hidden>Creating Booking...</span></button>
            </form>
          </section>
        </div><div data-portal-navigation-progress hidden class="absolute inset-0 grid place-content-center"><span data-navigation-spinner class="size-6 border-2 border-r-transparent motion-safe:animate-spin"></span></div></main>
        <div data-navigation-progress data-portal-url="http://product-feedback.localhost" data-loading-label="Loading..." data-loading-destination="Loading {0}..." role="status" hidden class="sr-only"><span data-navigation-progress-label>Loading...</span></div>
        <script src="/product-admin-list.js"></script><script src="/workflow-feedback.js"></script>
        </body></html>
        """;

    [Theory]
    [InlineData(390, false)]
    [InlineData(1440, true)]
    public async Task CreateLocksAllTemplatesPreservesPayloadAndAllowsRetryAfterFailure(int width, bool keyboard)
    {
        await InitializeAsync(width);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<IRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var posts = 0;
        await Page.RouteAsync($"{Origin}/create", async route =>
        {
            posts++;
            started.TrySetResult(route.Request);
            await release.Task;
            if (posts == 1) await route.FulfillAsync(new() { ContentType = "text/html", Body = Html.Replace("<h1>Products</h1>", "<h1>Products</h1><p role='alert'>Creation failed. Please try again.</p>") });
            else await route.FulfillAsync(new() { ContentType = "text/html", Body = "<h1>Product editor</h1>" });
        });
        var button = Page.GetByRole(AriaRole.Button, new() { Name = "Standard", Exact = true });
        var observation = await WorkflowFeedbackProbe.SubmissionAsync(Page);
        var click = keyboard ? button.PressAsync("Enter") : button.ClickAsync();
        try
        {
            var request = await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var state = await observation.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Contains("templateKey=standard", request.PostData);
            Assert.Contains("creationRequestId=2d6696d7", request.PostData);
            Assert.Equal("true", state.GetProperty("busy").GetString());
            Assert.Equal(1, state.GetProperty("spinnerCount").GetInt32());
            Assert.True(state.GetProperty("groupDisabled").GetBoolean());
            Assert.True(state.GetProperty("siblingPrevented").GetBoolean());
            Assert.True(state.GetProperty("navigationHidden").GetBoolean());
            Assert.Equal(1, posts);
            release.TrySetResult();
            await click;
            await Expect(Page.GetByRole(AriaRole.Alert)).ToContainTextAsync("try again");
            await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Standard", Exact = true })).ToBeEnabledAsync();
            await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Booking", Exact = true })).ToBeEnabledAsync();
            await Page.GetByRole(AriaRole.Button, new() { Name = "Standard", Exact = true }).ClickAsync();
            await Expect(Page.GetByRole(AriaRole.Heading)).ToHaveTextAsync("Product editor");
            await Expect(Page).ToHaveURLAsync($"{Origin}/create");
            Assert.Equal(2, posts);
        }
        finally { release.TrySetResult(); await click; }
    }

    [Theory]
    [InlineData(390)]
    [InlineData(1440)]
    public async Task OpeningProductUsesTheContentLoaderAndRecoversAfterErrorAndBack(int width)
    {
        await InitializeAsync(width);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fail = true;
        await Page.RouteAsync($"{Origin}/products/example", async route =>
        {
            started.TrySetResult();
            await release.Task;
            await route.FulfillAsync(new() { Status = fail ? 503 : 200, ContentType = "text/html", Body = fail ? "<h1>Product could not be opened. Please retry.</h1>" : "<h1>Product editor</h1>" });
        });
        var observation = await WorkflowFeedbackProbe.NavigationAsync(Page);
        var click = Page.GetByRole(AriaRole.Link, new() { Name = "Edit", Exact = true }).ClickAsync();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var state = await observation.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("Loading Example product...", state.GetProperty("text").GetString());
            Assert.True(state.GetProperty("contentHidden").GetBoolean());
            Assert.True(state.GetProperty("sidebarVisible").GetBoolean());
            Assert.True(state.GetProperty("spinnerVisible").GetBoolean());
            Assert.True(state.GetProperty("duplicatePrevented").GetBoolean());
            release.TrySetResult();
            await click;
            await Expect(Page.GetByRole(AriaRole.Heading)).ToContainTextAsync("Please retry");
            await Page.GoBackAsync();
            await Expect(Page.Locator("[data-portal-page-content]")).ToBeVisibleAsync();
            await Expect(Page.Locator("[data-portal-navigation-progress]")).ToBeHiddenAsync();
            fail = false;
            await Page.GetByRole(AriaRole.Link, new() { Name = "Edit", Exact = true }).ClickAsync();
            await Expect(Page.GetByRole(AriaRole.Heading)).ToHaveTextAsync("Product editor");
        }
        finally { release.TrySetResult(); await click; }
    }

    [Fact]
    public async Task BackRestoresAFreshCreationIntentSharedByAllTemplates()
    {
        await InitializeAsync(1440);
        var original = await Page.Locator("[data-product-creation-request]").First.InputValueAsync();
        await Page.EvaluateAsync("window.dispatchEvent(new PageTransitionEvent('pageshow', {persisted:true}))");
        var fresh = await Page.Locator("[data-product-creation-request]").First.InputValueAsync();
        Assert.NotEqual(original, fresh);
        Assert.True(Guid.TryParse(fresh, out _));
        await Expect(Page.Locator("[data-product-creation-request]").Last).ToHaveValueAsync(fresh);
    }

    [Fact]
    public async Task CancelledSubmitRestoresEveryTemplateAndReleasesTheGroup()
    {
        await InitializeAsync(1440);
        await Page.EvaluateAsync("""
            () => {
              window.addEventListener('submit', event => event.preventDefault(), {once:true});
              const form = document.querySelector('form');
              form.dispatchEvent(new SubmitEvent('submit', {bubbles:true,cancelable:true,submitter:form.querySelector('button')}));
              new FormData(form);
            }
            """);
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Booking", Exact = true })).ToBeEnabledAsync();
        await Expect(Page.Locator("[data-submit-spinner]")).ToHaveCountAsync(0);
        await Expect(Page.Locator("form").First).Not.ToHaveAttributeAsync("aria-busy", "true");
    }

    private async Task InitializeAsync(int width)
    {
        await Page.SetViewportSizeAsync(width, 900);
        await Context.RouteAsync($"{Origin}/**", async route =>
        {
            var pathname = new Uri(route.Request.Url).AbsolutePath;
            if (pathname.EndsWith(".js")) await route.FulfillAsync(new() { ContentType = "application/javascript", Body = await File.ReadAllTextAsync(TestAssetPaths.JavaScript(pathname.TrimStart('/'))) });
            else if (pathname == "/tailwind.css") await route.FulfillAsync(new() { ContentType = "text/css", Body = await File.ReadAllTextAsync(TestAssetPaths.Css("tailwind.generated.css")) });
            else await route.FulfillAsync(new() { ContentType = "text/html", Body = pathname == "/editor" ? "<h1>Product editor</h1>" : Html });
        });
        await Page.GotoAsync($"{Origin}/products");
    }
}
