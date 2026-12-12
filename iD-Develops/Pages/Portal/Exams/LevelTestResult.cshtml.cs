using iD_Develops.Data;
using iD_Develops.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Localization;

namespace iD_Develops.Pages.Portal.Exams;

[Authorize(Policy = "PortalUser")]
public sealed class LevelTestResultModel(
    ApplicationDbContext db,
    IExamVersionService versions,
    IParticipantAnswerService answers,
    IExamEvaluationService evaluation,
    IDataProtectionProvider protection,
    IStringLocalizer<iD_Develops.Pages.Examination.ResultsModel> localizer,
    LevelTestResultAccessService access,
    IApplicationUrlService urls)
    : iD_Develops.Pages.Examination.ResultsModel(db, versions, answers, evaluation, protection, localizer, access, urls)
{
    protected override bool IsPortalResult => true;
}
