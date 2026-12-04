using System.Globalization;

namespace iD_Develops.E2ETests;

public sealed class ExamCountdownInteractionTests : Microsoft.Playwright.Xunit.PageTest
{
    private const string ExamUrl = "http://timer.example.test/exam";

    [Theory]
    [InlineData(2100, -45)]
    [InlineData(2400, -45)]
    [InlineData(2100, 300)]
    [InlineData(2400, 300)]
    [InlineData(2100, 0)]
    public async Task Countdown_UsesServerTimeDespiteDeviceClockOffset(int durationSeconds, int clockOffsetSeconds)
    {
        await SetupAsync(durationSeconds, clockOffsetSeconds);
        Assert.InRange(await RemainingSecondsAsync(), durationSeconds - 3, durationSeconds);

        await Page.Clock.FastForwardAsync(10_000);
        Assert.InRange(await RemainingSecondsAsync(), durationSeconds - 13, durationSeconds - 10);

        // Changing the device clock while taking an exam must not change its remaining time.
        await Page.Clock.SetSystemTimeAsync(DateTime.UtcNow.AddHours(2));
        await Page.Clock.FastForwardAsync(1_000);
        Assert.InRange(await RemainingSecondsAsync(), durationSeconds - 14, durationSeconds - 11);
    }

    [Fact]
    public async Task Countdown_IncludesTimeSpentLoadingBeforeTimerStarts()
    {
        await SetupAsync(2100, 0, initializationDelayMilliseconds: 5_000);
        Assert.InRange(await RemainingSecondsAsync(), 2092, 2095);
    }

    [Theory]
    [InlineData(-45)]
    [InlineData(300)]
    public async Task Countdown_SubmitsOnceAtServerDeadline(int clockOffsetSeconds)
    {
        await SetupAsync(3, clockOffsetSeconds);
        await Page.Clock.FastForwardAsync(4_000);
        await Expect(Page.Locator("#countdown")).ToHaveTextAsync("00:00:00");
        await Expect(Page.Locator("#submitExam")).ToBeDisabledAsync();
        Assert.Equal(1, await Page.EvaluateAsync<int>("window.answerSaves"));
        Assert.Equal(1, await Page.EvaluateAsync<int>("window.submissions.length"));
        Assert.True(await Page.EvaluateAsync<bool>("window.submissions[0].force && window.submissions[0].timeoutTriggered"));

        await Page.Clock.FastForwardAsync(10_000);
        Assert.Equal(1, await Page.EvaluateAsync<int>("window.submissions.length"));
    }

    private async Task SetupAsync(int durationSeconds, int clockOffsetSeconds, int initializationDelayMilliseconds = 0)
    {
        var serverTime = DateTime.UtcNow;
        var deadline = serverTime.AddSeconds(durationSeconds);
        // Playwright's fake clock removes navigation timing entries. Use real
        // navigation timing for the test that delays loading the timer script.
        if (initializationDelayMilliseconds == 0)
            await Page.Clock.InstallAsync(new() { Time = serverTime.AddSeconds(clockOffsetSeconds).ToString("O", CultureInfo.InvariantCulture) });
        await Page.RouteAsync(ExamUrl, route => route.FulfillAsync(new()
        {
            ContentType = "text/html",
            Body = $$"""
                <!doctype html>
                <html><body>
                    <div id="countdown" data-duration="{{deadline.ToString("O", CultureInfo.InvariantCulture)}}"
                         data-server-time="{{serverTime.ToString("O", CultureInfo.InvariantCulture)}}">--:--:--</div>
                    <button type="button" id="submitExam">Submit exam</button>
                    <script>
                        window.answerSaves = 0;
                        window.submissions = [];
                        window.submitCurrentAnswer = async () => { window.answerSaves++; };
                        window.submitExam = options => {
                            window.submissions.push(options);
                            return new Promise(() => {});
                        };
                    </script>
                </body></html>
                """
        }));
        await Page.GotoAsync(ExamUrl);
        if (initializationDelayMilliseconds > 0)
            await Task.Delay(initializationDelayMilliseconds);
        await Page.AddScriptTagAsync(new() { Path = TestAssetPaths.JavaScript("timer.js") });
        await Page.EvaluateAsync("document.dispatchEvent(new Event('DOMContentLoaded'))");
    }

    private async Task<int> RemainingSecondsAsync()
    {
        var text = await Page.Locator("#countdown").InnerTextAsync();
        return (int)TimeSpan.ParseExact(text, @"hh\:mm\:ss", CultureInfo.InvariantCulture).TotalSeconds;
    }
}
