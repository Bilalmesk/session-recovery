using System.Globalization;
using SessionRecovery.Core;
using SessionRecovery.Preview;

internal static class RestoreIssueTextContracts
{
    internal static void Run(Action<bool, string> check)
    {
        var en = CultureInfo.GetCultureInfo("en-US");
        var ar = CultureInfo.GetCultureInfo("ar-MA");
        foreach (var (issue, code, english, arabic) in new[] {
            (RestoreIssue.Missing, "[R11]", "save a new snapshot", "احفظ لقطة جديدة"),
            (RestoreIssue.Access, "[R12]", "check folder access", "صلاحيات الوصول"),
            (RestoreIssue.Busy, "[R13]", "then retry", "أعد المحاولة"),
            (RestoreIssue.Duplicate, "[R14]", "already selected", "محدد بالفعل"),
            (RestoreIssue.Large, "[R15]", "512 MiB", "512 ميبيبايت"),
            (RestoreIssue.Linked, "[R16]", "direct, locally available", "مسارًا محليًا مباشرًا"),
            (RestoreIssue.Unsafe, "[R17]", "Open it manually", "افتحه يدويًا")
        })
        {
            var e = NativeLanguage.RestoreIssueText(en, issue);
            var a = NativeLanguage.RestoreIssueText(ar, issue);
            check(e.Contains(code) && e.Contains(english) && a.Contains(code) && a.Contains(arabic),
                $"{code} keeps the same support code and an actionable reason in both English and Arabic");
        }

        var reason = NativeLanguage.RestoreIssueText(ar, RestoreIssue.Missing);
        var none = NativeLanguage.BlockedRestoreStatus(ar, 7, reason, 0);
        var one = NativeLanguage.BlockedRestoreStatus(ar, 7, reason, 1);
        var many = NativeLanguage.BlockedRestoreStatus(ar, 7, reason, 23);
        check(none.Contains("العنصر 7") && none.Contains(reason) && none.Contains("لم يُفتح أي عنصر") &&
              none.Contains("من جديد") && !none.Contains("المتبقية"),
            "Arabic all-blocked guidance gives the displayed item number, reason and retry action");
        check(one.Contains("لم يُفتح أي عنصر") && one.Contains("المتبقية: 1") &&
              many.Contains("المتبقية: 23") && many.Contains(reason) && !many.Contains("Nothing opened"),
            "Arabic partial selection displays the actual remaining count, without calling it an approval");
        var englishStatus = NativeLanguage.BlockedRestoreStatus(en, 7,
            NativeLanguage.RestoreIssueText(en, RestoreIssue.Busy), 0);
        check(englishStatus.StartsWith("Item 7") && englishStatus.Contains("[R13]") &&
              englishStatus.Contains("Nothing opened. Select again to retry."),
            "English all-blocked review remains actionable");
        foreach (var name in new[] {"fr-FR", "es-ES", "de-DE", "pt-BR", "ru-RU", "zh-CN", "tr-TR"})
        {
            var culture = CultureInfo.GetCultureInfo(name);
            var status = NativeLanguage.BlockedRestoreStatus(culture, 7,
                NativeLanguage.RestoreIssueText(culture, RestoreIssue.Busy), 23);
            check(status.Contains("[R13]") && status.Contains("7") && status.Contains("23") &&
                  !status.Contains('{') && !status.Contains('}'), $"{name} renders the code and both counts");
        }
    }
}
