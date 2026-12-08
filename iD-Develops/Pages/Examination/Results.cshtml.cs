using System.Globalization;
using System.Text;
using iD_Develops.Data;
using iD_Develops.Enums;
using iD_Develops.Models;
using iD_Develops.Services;
using iD_Develops.Utilities;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace iD_Develops.Pages.Examination
{
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public class ResultsModel : PageModel
    {
        private const string PublicResultPurpose = "LevelTestPublicResult:v1";

        public sealed record ResultSummaryViewModel(
            Guid RecordId,
            string ExamName,
            DateTime StartDateTime,
            DateTime? EndDateTime,
            double Score,
            double MaxScore,
            int CorrectAnswers,
            int TotalQuestions,
            string GradeLabel,
            string GradeValue,
            string? CompletionText,
            string AdviceTitle,
            string AdviceText,
            int ScorePercentage);

        public sealed record QuestionReviewItem(
            int QuestionNumber,
            string QuestionHtml,
            string ResultLabel,
            bool IsCorrect,
            bool IsAnswered,
            string SubmittedAnswer,
            string CorrectAnswer,
            string? FeedbackHtml,
            string? FunFactHtml,
            IReadOnlyList<MultipleChoiceOptionReviewItem> MultipleChoiceOptions,
            string? ScenarioHtml,
            string? HelpHtml,
            string? ImageReference,
            string? AudioReference,
            double AwardedScore,
            double MaximumScore);

        public sealed record MultipleChoiceOptionReviewItem(
            string Key,
            string Text,
            bool IsSelected,
            bool IsCorrect);

        [BindProperty(SupportsGet = true)]
        public Guid RecordId { get; set; }

        [BindProperty(SupportsGet = true)]
        public string? Token { get; set; }

        public ResultSummaryViewModel? Summary { get; private set; }
        public IReadOnlyList<QuestionReviewItem> Questions { get; private set; } = Array.Empty<QuestionReviewItem>();
        public bool IsInvalidResult { get; private set; }
        public int? ExamVersionNumber { get; private set; }
        public int? TimeLimitSeconds { get; private set; }
        public int UnansweredCount => Questions.Count(question => !question.IsAnswered);
        public string? CourseAdviceText { get; private set; }
        public bool CourseAdviceRequiresContact { get; private set; }

        private readonly ApplicationDbContext _dbContext;
        private readonly IExamVersionService _examVersionService;
        private readonly IParticipantAnswerService _participantAnswerService;
        private readonly IExamEvaluationService _examEvaluationService;
        private readonly IDataProtector _publicResultProtector;
        private readonly IStringLocalizer<ResultsModel> _localizer;

        public ResultsModel(
            ApplicationDbContext dbContext,
            IExamVersionService examVersionService,
            IParticipantAnswerService participantAnswerService,
            IExamEvaluationService examEvaluationService,
            IDataProtectionProvider dataProtectionProvider,
            IStringLocalizer<ResultsModel> localizer)
        {
            _dbContext = dbContext;
            _examVersionService = examVersionService;
            _participantAnswerService = participantAnswerService;
            _examEvaluationService = examEvaluationService;
            _publicResultProtector = dataProtectionProvider.CreateProtector(PublicResultPurpose);
            _localizer = localizer;
        }

        public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
        {
            Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
            Response.Headers["Referrer-Policy"] = "no-referrer";
            ViewData["Title"] = _localizer["Title"];
            ViewData["BodyClass"] = "public-result-page";

            if (RecordId == Guid.Empty || string.IsNullOrWhiteSpace(Token) || !IsValidPublicResultToken(RecordId, Token))
            {
                IsInvalidResult = true;
                return Page();
            }

            var record = await _dbContext.Records
                .AsNoTracking()
                .Include(r => r.Exam)
                .Include(r => r.ExamVersion)
                .FirstOrDefaultAsync(r => r.Id == RecordId && !r.IsDeleted, cancellationToken);

            if (!await IsDisplayableLevelTestRecordAsync(record))
            {
                IsInvalidResult = true;
                return Page();
            }

            var exam = await _examVersionService.GetExamForEvaluationAsync(record!.ExamId, record.ExamVersionId);
            if (exam == null || !PublicLevelTests.IsPublicTest(exam.PublicSlug))
            {
                IsInvalidResult = true;
                return Page();
            }

            ExamVersionNumber = record.ExamVersion?.VersionNumber;
            TimeLimitSeconds = exam.TimeLimitSeconds;
            var answers = await _participantAnswerService.GetParticipantAnswersByRecordIdAsync(RecordId) ?? new List<ParticipantAnswer>();
            var evaluation = _examEvaluationService.EvaluateExam(exam, answers);
            var answersByQuestionId = evaluation.ParticipantAnswers.ToDictionary(a => a.QuestionId);
            var orderedQuestions = evaluation.Questions.OrderBy(q => q.QuestionNumber).ToList();
            var correctCount = evaluation.ParticipantAnswers.Count(a => a.IsCorrect);

            Summary = BuildSummary(record, exam, evaluation.Score, evaluation.MaxScore, correctCount, orderedQuestions.Count);
            if (evaluation.MaxScore > 0 && orderedQuestions.Count > 0 &&
                PublicLevelTestAdvice.Resolve(exam.PublicSlug, evaluation.Score) is { } courseAdvice)
            {
                CourseAdviceText = _localizer[courseAdvice.MessageKey, courseAdvice.Level, courseAdvice.Course];
                CourseAdviceRequiresContact = courseAdvice.ContactRequired;
            }
            Questions = orderedQuestions
                .Select(question => BuildQuestionReviewItem(question, answersByQuestionId))
                .ToList();

            return Page();
        }

        public static string CreatePublicResultToken(IDataProtectionProvider dataProtectionProvider, Guid recordId, string email)
        {
            var protector = dataProtectionProvider.CreateProtector(PublicResultPurpose);
            var payload = $"{recordId:N}|{email.Trim().ToLowerInvariant()}";
            return WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(protector.Protect(payload)));
        }

        private ResultSummaryViewModel BuildSummary(iD_Develops.Models.Record record, Exam exam, double score, double maxScore, int correctCount, int totalQuestions)
        {
            maxScore = maxScore > 0 ? maxScore : ResolveMaxScore(exam);
            var grade = ExamResultGrade.Resolve(exam, score, maxScore, correctCount, totalQuestions, CultureInfo.CurrentUICulture);
            var scorePercentage = maxScore <= 0
                ? 0
                : Math.Clamp((int)Math.Round(score / maxScore * 100d, MidpointRounding.AwayFromZero), 0, 100);

            return new ResultSummaryViewModel(
                record.Id,
                exam.Name,
                record.StartDateTime,
                record.EndDateTime,
                score,
                maxScore,
                correctCount,
                totalQuestions,
                _localizer[grade.LabelKey],
                grade.Value,
                ResolveLocalized(exam.CompletionTextPrimary, exam.CompletionTextSecondary),
                _localizer["AdviceTitle"],
                _localizer["ResultAdvice"],
                scorePercentage);
        }

        private QuestionReviewItem BuildQuestionReviewItem(Question question, IReadOnlyDictionary<int, ParticipantAnswer> answersByQuestionId)
        {
            answersByQuestionId.TryGetValue(question.Id, out var participantAnswer);
            var isCorrect = participantAnswer?.IsCorrect == true;
            var isAnswered = !string.IsNullOrWhiteSpace(participantAnswer?.AnswerText);

            return new QuestionReviewItem(
                question.QuestionNumber,
                question.Text,
                isCorrect ? _localizer["CorrectLabel"] : participantAnswer?.AwardedScore > 0 ? _localizer["PartialLabel"]
                    : isAnswered ? _localizer["IncorrectLabel"] : _localizer["UnansweredLabel"],
                isCorrect,
                isAnswered,
                FormatAnswer(question, participantAnswer?.AnswerText, emptyFallback: _localizer["NoAnswerSubmitted"]),
                FormatCorrectAnswers(question),
                question.Feedback,
                question.FunFact,
                BuildMultipleChoiceOptions(question, participantAnswer?.AnswerText),
                question.Scenario,
                question.MessageBeforeQuestion,
                question.ImageReference,
                question.AudioReference,
                participantAnswer?.AwardedScore ?? 0,
                ResolveQuestionScore(question));
        }

        private bool IsValidPublicResultToken(Guid recordId, string token)
        {
            try
            {
                var protectedPayload = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(token));
                var payload = _publicResultProtector.Unprotect(protectedPayload);
                var parts = payload.Split('|', 2, StringSplitOptions.TrimEntries);
                return parts.Length == 2 && Guid.TryParseExact(parts[0], "N", out var tokenRecordId) && tokenRecordId == recordId;
            }
            catch
            {
                return false;
            }
        }

        private async Task<bool> IsDisplayableLevelTestRecordAsync(iD_Develops.Models.Record? record)
        {
            return record != null
                && record.ExamStatus == ExamStatus.Completed
                && PublicLevelTests.IsPublicTest(record.ExamVersion?.ChangesJson != null
                        ? (await _examVersionService.GetPublishedDescriptorAsync(record.ExamId, record.ExamVersionId))?.PublicSlug
                        : record.ExamVersionId.HasValue ? record.ExamVersion?.PublicSlug : record.Exam?.PublicSlug);
        }

        private string? ResolveLocalized(string? primary, string? secondary)
        {
            var isDutch = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("nl", StringComparison.OrdinalIgnoreCase);
            return isDutch
                ? (string.IsNullOrWhiteSpace(primary) ? secondary : primary)
                : (string.IsNullOrWhiteSpace(secondary) ? primary : secondary);
        }

        private static string FormatNumber(double value)
            => Math.Abs(value % 1) < 0.001 ? value.ToString("0", CultureInfo.InvariantCulture) : value.ToString("0.##", CultureInfo.InvariantCulture);

        private static double ResolveQuestionScore(Question question)
            => ExamScoring.MaximumPoints(question);

        private static double ResolveMaxScore(Exam exam)
        {
            return exam.Questions
                .Select(ResolveQuestionScore)
                .DefaultIfEmpty(0d)
                .Sum();
        }

        private string FormatCorrectAnswers(Question question)
        {
            if (question is OpenQuestion open && open.OpenAnswerFields.Count > 0)
                return OpenAnswerService.FormatAcceptedAnswers(open, "—");
            if (question.CorrectAnswers == null || question.CorrectAnswers.Count == 0)
                return _localizer["NoModelAnswer"];

            return string.Join(" / ", question.CorrectAnswers.Select(answer => FormatAnswer(question, answer.Text, emptyFallback: _localizer["NoModelAnswer"])));
        }

        private static string FormatAnswer(Question question, string? answerText, string emptyFallback)
        {
            if (question is OpenQuestion open && open.OpenAnswerFields.Count > 0)
                return OpenAnswerService.FormatAnswer(open, answerText, emptyFallback);
            if (string.IsNullOrWhiteSpace(answerText))
                return emptyFallback;

            if (question is MultipleChoiceQuestion multipleChoiceQuestion)
            {
                var key = answerText.Trim().ToUpperInvariant();
                var optionText = key switch
                {
                    "A" => multipleChoiceQuestion.MultipleChoiceAnswer?.AnswerA,
                    "B" => multipleChoiceQuestion.MultipleChoiceAnswer?.AnswerB,
                    "C" => multipleChoiceQuestion.MultipleChoiceAnswer?.AnswerC,
                    "D" => multipleChoiceQuestion.MultipleChoiceAnswer?.AnswerD,
                    _ => null
                };

                return string.IsNullOrWhiteSpace(optionText) ? key : $"{key}. {optionText}";
            }

            return answerText.Trim();
        }

        private static IReadOnlyList<MultipleChoiceOptionReviewItem> BuildMultipleChoiceOptions(Question question, string? submittedAnswer)
        {
            if (question is not MultipleChoiceQuestion multipleChoiceQuestion || multipleChoiceQuestion.MultipleChoiceAnswer == null)
                return Array.Empty<MultipleChoiceOptionReviewItem>();

            var submittedKey = NormalizeAnswerKey(submittedAnswer);
            var correctKeys = question.CorrectAnswers?
                .Select(answer => NormalizeAnswerKey(answer.Text))
                .OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
                ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var options = new (string Key, string? Text)[]
            {
                ("A", multipleChoiceQuestion.MultipleChoiceAnswer.AnswerA),
                ("B", multipleChoiceQuestion.MultipleChoiceAnswer.AnswerB),
                ("C", multipleChoiceQuestion.MultipleChoiceAnswer.AnswerC),
                ("D", multipleChoiceQuestion.MultipleChoiceAnswer.AnswerD)
            };

            return options
                .Where(option => !string.IsNullOrWhiteSpace(option.Text))
                .Select(option => new MultipleChoiceOptionReviewItem(
                    option.Key,
                    option.Text!.Trim(),
                    string.Equals(submittedKey, option.Key, StringComparison.OrdinalIgnoreCase),
                    correctKeys.Contains(option.Key)))
                .ToList();
        }

        private static string? NormalizeAnswerKey(string? answerText)
        {
            if (string.IsNullOrWhiteSpace(answerText))
                return null;

            var trimmed = answerText.Trim();
            if (trimmed.Length == 1 && char.IsLetter(trimmed[0]))
                return trimmed.ToUpperInvariant();

            return null;
        }
    }
}
