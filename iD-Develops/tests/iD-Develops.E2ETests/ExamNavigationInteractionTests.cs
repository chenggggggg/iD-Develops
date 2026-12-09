using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Playwright;

namespace iD_Develops.E2ETests;

public sealed class ExamNavigationInteractionTests : DiagnosticPageTest
{
    private const string ExamUrl = "http://exam-navigation.test/en-us/examination/level-test/8a669b08-8c79-4d7d-aea5-7557e3d17fb7";
    private const string CompletedUrl = "http://exam-navigation.test/completed";
    private readonly Dictionary<int, string> _answers = [];
    private readonly List<int> _loads = [];
    private bool _failSave;
    private bool _failLoad;
    private TaskCompletionSource? _holdLoad;
    private readonly TaskCompletionSource _loadStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Theory]
    [InlineData(320)]
    [InlineData(1440)]
    public async Task PreviousNextAndOverview_PreserveAnswersAndUseOrderedPositions(int width)
    {
        await Page.SetViewportSizeAsync(width, 844);
        await SetupAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Previous question", Exact = true })).ToBeDisabledAsync();
        await Expect(Page.Locator("[data-exam-progress]")).ToHaveTextAsync("Question 1/3");
        await Page.GetByLabel("Answer", new() { Exact = true }).FillAsync("My first answer");
        await Page.GetByRole(AriaRole.Button, new() { Name = "All questions", Exact = true }).ClickAsync();
        await Expect(Page.Locator("#question-container")).ToBeHiddenAsync();
        await Expect(Page.GetByRole(AriaRole.Group, new() { Name = "Question navigation", Exact = true })).ToBeVisibleAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Back to question", Exact = true }).ClickAsync();
        await Expect(Page.GetByLabel("Answer", new() { Exact = true })).ToHaveValueAsync("My first answer");
        await Expect(Page.GetByLabel("Answer", new() { Exact = true })).ToBeFocusedAsync();

        await Page.GetByRole(AriaRole.Button, new() { Name = "Next question", Exact = true }).ClickAsync();
        await Expect(Page.Locator("#questionId")).ToHaveValueAsync("29");
        await Expect(Page.Locator("[data-exam-progress]")).ToHaveTextAsync("Question 2/3");
        Assert.Equal("My first answer", _answers[11]);
        await Page.GetByRole(AriaRole.Button, new() { Name = "All questions", Exact = true }).ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Question 3", Exact = true }).ClickAsync();
        await Expect(Page.Locator("#questionId")).ToHaveValueAsync("73");
        await Expect(Page.Locator("[data-exam-progress]")).ToHaveTextAsync("Question 3/3");
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Next question", Exact = true })).ToBeDisabledAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "All questions", Exact = true }).ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Question 1", Exact = true }).ClickAsync();
        await Expect(Page.GetByLabel("Answer", new() { Exact = true })).ToHaveValueAsync("My first answer");
        Assert.True(await Page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        await Expect(Page.Locator("#submitExam")).ToBeInViewportAsync();
    }

    [Fact]
    public async Task FailedSave_KeepsAnswerAndQuestionUntilRetrySucceeds()
    {
        await SetupAsync();
        _failSave = true;
        await Page.GetByLabel("Answer", new() { Exact = true }).FillAsync("Keep this answer");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Next question", Exact = true }).ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Alert)).ToContainTextAsync("could not be saved");
        await Expect(Page.Locator("#questionId")).ToHaveValueAsync("11");
        await Expect(Page.GetByLabel("Answer", new() { Exact = true })).ToHaveValueAsync("Keep this answer");
        Assert.Empty(_loads);
        _failSave = false;
        await Page.GetByRole(AriaRole.Button, new() { Name = "Next question", Exact = true }).ClickAsync();
        await Expect(Page.Locator("#questionId")).ToHaveValueAsync("29");
        Assert.Equal("Keep this answer", _answers[11]);
    }

    [Fact]
    public async Task FailedQuestionLoad_KeepsOverviewAndAnswerAndAllowsRetry()
    {
        await SetupAsync();
        await Page.GetByLabel("Answer", new() { Exact = true }).FillAsync("Still here");
        _failLoad = true;
        await Page.GetByRole(AriaRole.Button, new() { Name = "All questions", Exact = true }).ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Question 2", Exact = true }).ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Alert)).ToContainTextAsync("could not be loaded");
        await Expect(Page.Locator("[data-exam-overview]")).ToBeVisibleAsync();
        await Expect(Page.Locator("#questionId")).ToHaveValueAsync("11");
        await Page.Keyboard.PressAsync("Escape");
        await Expect(Page.GetByLabel("Answer", new() { Exact = true })).ToHaveValueAsync("Still here");
        _failLoad = false;
        await Page.GetByRole(AriaRole.Button, new() { Name = "Next question", Exact = true }).ClickAsync();
        await Expect(Page.Locator("#questionId")).ToHaveValueAsync("29");
    }

    [Fact]
    public async Task RapidNavigation_UsesOneRequestAndRestoresControlsAfterLoading()
    {
        await SetupAsync();
        _holdLoad = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await Page.EvaluateAsync("() => { window.loadQuestion(29); window.loadQuestion(73); }");
            await _loadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Next question", Exact = true })).ToBeDisabledAsync();
            Assert.Single(_loads);
            _holdLoad.TrySetResult();
            await Expect(Page.Locator("#questionId")).ToHaveValueAsync("29");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Next question", Exact = true }).ClickAsync();
            await Expect(Page.Locator("#questionId")).ToHaveValueAsync("73");
            Assert.Equal(new[] { 29, 73 }, _loads);
        }
        finally { _holdLoad.TrySetResult(); }
    }

    [Fact]
    public async Task SubmittingDuringNavigation_CancelsThePendingQuestionAndCompletes()
    {
        await SetupAsync();
        _holdLoad = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await Page.GetByRole(AriaRole.Button, new() { Name = "Next question", Exact = true }).ClickAsync();
            await _loadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Page.Locator("#submitExam").ClickAsync();
            await Expect(Page).ToHaveURLAsync(CompletedUrl);
        }
        finally { _holdLoad.TrySetResult(); }
    }

    [Fact]
    public async Task TimerExpiryFromOverview_SubmitsTheMountedCurrentAnswer()
    {
        await Page.Clock.InstallAsync();
        await SetupAsync(timerSeconds: 3);
        await Page.GetByLabel("Answer", new() { Exact = true }).FillAsync("Saved from overview");
        await Page.GetByRole(AriaRole.Button, new() { Name = "All questions", Exact = true }).ClickAsync();
        await Page.Clock.FastForwardAsync(4_000);
        await Expect(Page).ToHaveURLAsync(CompletedUrl);
        Assert.Equal("Saved from overview", _answers[11]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task EmptyAndSingleQuestionExams_DoNotNavigateOutsideTheirBounds(int questionCount)
    {
        await SetupAsync(questionCount: questionCount);
        await Expect(Page.Locator("[data-exam-previous]")).ToBeDisabledAsync();
        await Expect(Page.Locator("[data-exam-next]")).ToBeDisabledAsync();
        await Expect(Page.Locator("[data-exam-progress]")).ToHaveTextAsync($"Question {questionCount}/{questionCount}");
        if (questionCount == 0)
            await Expect(Page.Locator("[data-exam-overview-toggle]")).ToBeDisabledAsync();
        else
        {
            await Page.GetByLabel("Answer", new() { Exact = true }).FillAsync("Keep the only answer");
            await Page.Locator("[data-exam-overview-toggle]").ClickAsync();
            await Page.GetByRole(AriaRole.Button, new() { Name = "Question 1", Exact = true }).ClickAsync();
            await Expect(Page.GetByLabel("Answer", new() { Exact = true })).ToHaveValueAsync("Keep the only answer");
            Assert.Empty(_loads);
        }
    }

    private async Task SetupAsync(int? timerSeconds = null, int questionCount = 3)
    {
        var now = DateTime.UtcNow;
        var buttons = string.Join("", new[] { 11, 29, 73 }.Take(questionCount).Select((id, index) =>
            $"<button data-action='load-question' data-question-id='{id}'{(index == 0 ? " aria-current='page'" : "")}>Question {index + 1}</button>"));
        await Page.RouteAsync(CompletedUrl, route => route.FulfillAsync(new() { ContentType = "text/html", Body = "<h1>Completed</h1>" }));
        await Page.RouteAsync($"{ExamUrl}?handler=*", async route =>
        {
            var query = QueryHelpers.ParseQuery(new Uri(route.Request.Url).Query);
            switch (query["handler"].ToString())
            {
                case "SubmitAnswer":
                    if (_failSave) { await route.FulfillAsync(new() { Status = 503, Body = "Unavailable" }); return; }
                    _answers[int.Parse(FormField(route.Request.PostData, "questionId"), CultureInfo.InvariantCulture)] = FormField(route.Request.PostData, "answer");
                    break;
                case "QuestionShell":
                    var id = int.Parse(query["questionId"].ToString(), CultureInfo.InvariantCulture);
                    _loads.Add(id);
                    _loadStarted.TrySetResult();
                    if (_holdLoad != null) await _holdLoad.Task;
                    await route.FulfillAsync(new() { Status = _failLoad ? 503 : 200, ContentType = "text/html", Body = QuestionHtml(id) });
                    return;
                case "SubmitExam":
                    await route.FulfillAsync(new() { ContentType = "application/json", Body = $$"""{"success":true,"redirectUrl":"{{CompletedUrl}}"}""" });
                    return;
            }
            await route.FulfillAsync(new() { ContentType = "application/json", Body = """{"success":true}""" });
        });
        await Page.RouteAsync(ExamUrl, route => route.FulfillAsync(new()
        {
            ContentType = "text/html",
            Body = $$"""
                <!doctype html><html><body>
                <input id="ExamId" type="hidden" value="7" /><input id="RecordId" type="hidden" value="8a669b08-8c79-4d7d-aea5-7557e3d17fb7" />
                <main class="px-4 pb-36">
                  <div id="countdown" data-duration="{{now.AddSeconds(timerSeconds ?? 3600).ToString("O", CultureInfo.InvariantCulture)}}" data-server-time="{{now.ToString("O", CultureInfo.InvariantCulture)}}"></div>
                  <p role="alert" hidden data-exam-navigation-error></p>
                  <section hidden id="examQuestionOverview" data-exam-overview data-save-error="Your answer could not be saved. Please try again." data-load-error="This question could not be loaded. Please try again.">
                    <h2 tabindex="-1">All questions</h2><button data-exam-overview-close>Back to question</button>
                    <div role="group" aria-label="Question navigation">
                      {{buttons}}
                    </div>
                  </section>
                  <div id="question-container"><div id="questionHost">{{(questionCount > 0 ? QuestionHtml(11) : "")}}</div></div>
                </main>
                <div data-exam-taking-navigation class="fixed inset-x-0 bottom-0 bg-white p-4">
                  <button data-exam-previous aria-label="Previous question">Previous</button>
                  <span data-exam-progress data-format="Question {current} of {{questionCount}}" data-display-format="Question {current}/{{questionCount}}">Question {{(questionCount > 0 ? 1 : 0)}}/{{questionCount}}</span>
                  <button data-exam-next aria-label="Next question">Next</button>
                  <button data-exam-overview-toggle>All questions</button><button id="submitExam">Submit exam</button>
                </div>
                </body></html>
                """
        }));
        await Page.GotoAsync(ExamUrl);
        await Page.AddStyleTagAsync(new() { Path = TestAssetPaths.Css("tailwind.generated.css") });
        await Page.AddScriptTagAsync(new() { Path = TestAssetPaths.JavaScript("exam-pagination.js") });
        if (timerSeconds.HasValue) await Page.AddScriptTagAsync(new() { Path = TestAssetPaths.JavaScript("timer.js") });
        await Page.EvaluateAsync("document.dispatchEvent(new Event('DOMContentLoaded'))");
    }

    private string QuestionHtml(int id)
        => $"<input id='questionId' type='hidden' value='{id}' /><label for='answer'>Answer</label><textarea id='answer' name='answer'>{WebUtility.HtmlEncode(_answers.GetValueOrDefault(id, ""))}</textarea>";

    private static string FormField(string? body, string name)
        => Regex.Match(body ?? "", $"name=\"{name}\"\\r?\\n\\r?\\n(.*?)(?=\\r?\\n--)", RegexOptions.Singleline).Groups[1].Value;
}
