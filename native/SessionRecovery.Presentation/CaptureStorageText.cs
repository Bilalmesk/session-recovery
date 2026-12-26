using System.Globalization;

namespace SessionRecovery.Presentation;

public sealed record CaptureStorageText(string Caption,string ActiveBytes,string Detail)
{
    public static CaptureStorageText Format(long? readableActiveBytes,long? freeBytes,CultureInfo culture)
    {
        bool arabic=culture.TwoLetterISOLanguageName=="ar";
        string L(string en,string ar)=>arabic?ar:en;
        string Size(long bytes)
        {
            if(bytes<1024) return bytes.ToString("N0",culture)+" B";
            var (value,unit)=bytes>=(1L<<30)?(bytes/(double)(1L<<30),"GiB"):
                bytes>=(1L<<20)?(bytes/(double)(1L<<20),"MiB"):(bytes/1024.0,"KiB");
            return value.ToString("N1",culture)+" "+unit;
        }
        string unavailable=L("unavailable","غير متاح");
        string active=L("Readable active captures: ","اللقطات النشطة المقروءة: ")+
            (readableActiveBytes is long lengths?Size(lengths):unavailable);
        string free=L("Free space on profile drive: ","المساحة الحرة على قرص الملف الشخصي: ")+
            (freeBytes is long available?Size(available):unavailable);
        string scope=L("Logical file lengths; excludes archive, unreadable captures and other profile data.",
            "أطوال الملفات المنطقية؛ لا تشمل الأرشيف أو اللقطات غير المقروءة أو بقية بيانات الملف الشخصي.");
        return new(L("READABLE ACTIVE CAPTURES","اللقطات النشطة المقروءة"),
            readableActiveBytes is long bytes?Size(bytes):"—",
            string.Join("\n",active,free,scope));
    }
}
