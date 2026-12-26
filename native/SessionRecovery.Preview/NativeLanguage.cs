using System.Globalization;
using SessionRecovery.Core;

namespace SessionRecovery.Preview;

internal static class NativeLanguage
{
    internal static readonly string[] Names=["System","English","العربية","Français","Español","Deutsch","Português","Русский","中文","Türkçe"];
    private static readonly string[] Codes=["","en","ar","fr","es","de","pt","ru","zh","tr"];
    private static readonly string[] Locales=["","en-US","ar-MA","fr-FR","es-ES","de-DE","pt-BR","ru-RU","zh-CN","tr-TR"];
    public static CultureInfo Load()
    {
        int index=0;
        try { index=DesktopPreferenceStore.ForCurrentUser().Read().Language; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        if(index==0) index=Array.IndexOf(Codes,CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
        return CultureInfo.GetCultureInfo(Locales[index<=0?1:index]);
    }

    public static string Label(CultureInfo culture,string english,string arabic)
    {
        int i=Array.IndexOf(Codes,culture.TwoLetterISOLanguageName);
        if(i==2) return arabic;
        if(i<3 || !Labels.TryGetValue(english,out var row)) return english;
        return row[i-3];
    }

    internal static string RestoreIssueText(CultureInfo culture, RestoreIssue issue)
    {
        string L(string en, string ar) => Label(culture, en, ar);
        return issue switch
        {
            RestoreIssue.Missing => L("Missing [R11] · Reopen the app or folder and save a new snapshot.",
                "غير موجود [R11] · أعد فتح التطبيق أو المجلد ثم احفظ لقطة جديدة."),
            RestoreIssue.Access => L("Access denied [R12] · Open this app from Start or check folder access.",
                "الوصول مرفوض [R12] · افتح التطبيق من قائمة ابدأ أو تحقّق من صلاحيات الوصول إلى المجلد."),
            RestoreIssue.Busy => L("In use [R13] · Wait for the app or its updater to finish, then retry.",
                "قيد الاستخدام [R13] · انتظر انتهاء التطبيق أو انتهاء تحديثه، ثم أعد المحاولة."),
            RestoreIssue.Duplicate => L("Duplicate [R14] · The same target is already selected.",
                "مكرر [R14] · هذا العنصر محدد بالفعل."),
            RestoreIssue.Large => L("Unsupported size [R15] · Choose a nonempty application up to 512 MiB.",
                "الحجم غير مدعوم [R15] · اختر ملف تطبيق غير فارغ لا يتجاوز حجمه 512 ميبيبايت."),
            RestoreIssue.Linked => L("Linked or unavailable [R16] · Use a direct, locally available location.",
                "مرتبط أو غير متاح [R16] · استخدم مسارًا محليًا مباشرًا ومتاحًا."),
            _ => L("Unsupported target [R17] · Open it manually and capture again.",
                "عنصر غير مدعوم [R17] · افتحه يدويًا ثم احفظ لقطة جديدة.")
        };
    }

    internal static string BlockedRestoreStatus(CultureInfo culture, int itemNumber, string reason, int remaining)
    {
        var format = remaining == 0
            ? Label(culture, "Item {0} · {1} Nothing opened. Select again to retry.",
                "العنصر {0} · {1} لم يُفتح أي عنصر. حدّد العناصر من جديد لإعادة المحاولة.")
            : Label(culture, "Item {0} · {1} Nothing opened. Review the {2} remaining items to continue.",
                "العنصر {0} · {1} لم يُفتح أي عنصر. العناصر المتبقية: {2}. راجعها للمتابعة.");
        return string.Format(culture, format, itemNumber, reason, remaining);
    }

    private static readonly Dictionary<string,string[]> Labels=Translations.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
        .Select(line=>line.Split('|')).Where(parts=>parts.Length==8).ToDictionary(parts=>parts[0],parts=>parts[1..]);
    private const string Translations="""
Capture now|Capturer|Capturar|Aufnehmen|Capturar|Снять|立即捕获|Şimdi kaydet
Review a restore|Préparer la restauration|Revisar restauración|Wiederherstellung prüfen|Rever restauração|Проверить восстановление|检查恢复|Geri yüklemeyi incele
Save capture|Enregistrer|Guardar captura|Speichern|Salvar captura|Сохранить|保存快照|Kaydet
Cancel|Annuler|Cancelar|Abbrechen|Cancelar|Отмена|取消|İptal
Save|Enregistrer|Guardar|Speichern|Salvar|Сохранить|保存|Kaydet
Close|Fermer|Cerrar|Schließen|Fechar|Закрыть|关闭|Kapat
All|Tous|Todas|Alle|Todas|Все|全部|Tümü
Pinned|Épinglées|Fijadas|Angeheftet|Fixadas|Закреплённые|已固定|Sabitlenenler
Workspaces|Espaces de travail|Espacios|Arbeitsbereiche|Espaços|Рабочие области|工作区|Çalışma alanları
Check|Vérifier|Comprobar|Prüfen|Verificar|Проверить|检查|Kontrol
Settings|Paramètres|Ajustes|Einstellungen|Configurações|Настройки|设置|Ayarlar
Edit capture|Modifier|Editar|Bearbeiten|Editar|Изменить|编辑快照|Düzenle
System|Système|Sistema|System|Sistema|Система|系统|Sistem
Light|Clair|Claro|Hell|Claro|Светлая|浅色|Açık
Dark|Sombre|Oscuro|Dunkel|Escuro|Тёмная|深色|Koyu
Note|Note|Nota|Notiz|Nota|Заметка|备注|Not
Workspace name|Nom de l’espace|Nombre del espacio|Name des Arbeitsbereichs|Nome do espaço|Имя рабочей области|工作区名称|Alan adı
Pin this capture|Épingler|Fijar|Anheften|Fixar|Закрепить|固定快照|Sabitle
Capture exclusions|Exclusions|Exclusiones|Ausschlüsse|Exclusões|Исключения|捕获排除项|Hariç tutulanlar
Protection|Protection|Protección|Schutz|Proteção|Защита|保护|Koruma
Recovery Kit|Kit de récupération|Kit de recuperación|Wiederherstellungskit|Kit de recuperação|Набор восстановления|恢复包|Kurtarma kiti
Diagnostics|Diagnostic|Diagnóstico|Diagnose|Diagnóstico|Диагностика|诊断|Tanılama
Support report|Rapport|Informe|Bericht|Relatório|Отчёт|支持报告|Destek raporu
Review undo|Examiner l’annulation|Revisar deshacer|Rücknahme prüfen|Rever reversão|Проверить отмену|检查撤销|Geri almayı incele
To tray|Réduire|Minimizar|Minimieren|Minimizar|Свернуть|最小化|Küçült
Paused|En pause|En pausa|Pausiert|Em pausa|Пауза|已暂停|Duraklatıldı
Protection on|Protection active|Protección activa|Schutz aktiv|Proteção ativa|Защита включена|保护已开启|Koruma açık
Search history, notes or workspaces|Rechercher dans l’historique|Buscar en el historial|Verlauf durchsuchen|Buscar no histórico|Поиск в истории|搜索历史、备注或工作区|Geçmişte ara
Local capture history|Historique local|Historial local|Lokaler Verlauf|Histórico local|Локальная история|本地快照历史|Yerel geçmiş
Capture this workspace|Capturer cet espace|Capturar este espacio|Arbeitsbereich erfassen|Capturar este espaço|Снимок рабочей области|捕获此工作区|Çalışma alanını kaydet
Open from a saved capture|Ouvrir une capture|Abrir captura|Aufnahme öffnen|Abrir captura|Открыть снимок|打开快照|Kaydı aç
App|Application|Aplicación|App|Aplicativo|Приложение|应用|Uygulama
Folder|Dossier|Carpeta|Ordner|Pasta|Папка|文件夹|Klasör
Choose items to open|Choisir les éléments|Elegir elementos|Elemente wählen|Escolher itens|Выберите элементы|选择要打开的项目|Ögeleri seç
Confirm these items|Confirmer ces éléments|Confirmar elementos|Elemente bestätigen|Confirmar itens|Подтвердите элементы|确认这些项目|Ögeleri onayla
Review selection|Vérifier la sélection|Revisar selección|Auswahl prüfen|Rever seleção|Проверить выбор|检查选择|Seçimi incele
I checked these exact locations|J’ai vérifié ces emplacements|He verificado estas ubicaciones|Ich habe diese Orte geprüft|Verifiquei estes locais|Я проверил эти пути|我已核实这些位置|Bu konumları doğruladım
Open selected items|Ouvrir la sélection|Abrir selección|Auswahl öffnen|Abrir selecionados|Открыть выбранное|打开所选项目|Seçilenleri aç
Back to selection|Retour à la sélection|Volver a la selección|Zurück zur Auswahl|Voltar à seleção|Назад к выбору|返回选择|Seçime dön
Back to capture history|Retour à l’historique|Volver al historial|Zurück zum Verlauf|Voltar ao histórico|К истории|返回历史|Geçmişe dön
Done|Terminé|Hecho|Fertig|Concluído|Готово|完成|Bitti
Select matches|Sélectionner|Seleccionar|Treffer wählen|Selecionar|Выбрать|选择匹配项|Eşleşenleri seç
Colour palette|Palette|Paleta|Farbpalette|Paleta|Палитра|配色|Renk paleti
Language after restart|Langue après redémarrage|Idioma al reiniciar|Sprache nach Neustart|Idioma ao reiniciar|Язык после перезапуска|重启后语言|Yeniden başlatma sonrası dil
""";
}
