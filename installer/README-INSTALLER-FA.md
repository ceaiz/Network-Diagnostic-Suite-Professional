# رفع خطای ساخت اینستالر (GitHub Actions)

## مشکل چی بود؟

در مرحله «Build installer»، اسکریپت NSIS در **خط ۶۷** فایل `installer/setup.nsi` دنبال این فایل می‌گشت:

```
...\publish\NetworkDiagnosticSuiteProfessional.exe
```

ولی خروجی مرحله Publish در مسیر دیگری ذخیره شده بود؛ برای همین NSIS با خطای

```
File: "...publish\NetworkDiagnosticSuiteProfessional.exe" -> no files found
```

متوقف شد و چون فایل Setup ساخته نشد، مرحله `Move-Item` هم خطای «Cannot find path» داد.

**ریشه مشکل: ناهماهنگی مسیر بین workflow و اسکریپت NSIS بود** (نه مشکل کد برنامه — تست‌ها و Publish هر دو موفق بودند).

## راه‌حل

دو فایل زیر **جایگزین** فایل‌های فعلی در ریپو بشوند (مسیر دقیق داخل zip همان مسیر ریپو است):

| فایل داخل zip | مسیر در ریپو |
|---|---|
| `.github/workflows/installer.yml` | `.github/workflows/installer.yml` |
| `installer/setup.nsi` | `installer/setup.nsi` |

این دو فایل به‌صورت جفت طراحی شده‌اند:

- workflow خروجی Publish را با `--output publish` در پوشه `publish` ریشه ریپو می‌گذارد.
- `setup.nsi` دقیقاً همان مسیر را می‌خواند: `..\publish\NetworkDiagnosticSuiteProfessional.exe`.
- یک مرحله جدید **«Verify publish output»** اضافه شده که قبل از NSIS محتوای پوشه publish را چاپ می‌کند و اگر exe نباشد، پیام خطای واضح می‌دهد (نه خطای مبهم NSIS).

## اجرا

1. هر دو فایل را جایگزین کن، commit و push کن.
2. در گیت‌هاب به تب **Actions** برو → workflow با نام **installer** → **Run workflow**.
3. بعد از اتمام، فایل `NetworkDiagnosticSuite-Setup-x.x.x.exe` در بخش **Artifacts** همان run قابل دانلود است.

## انتشار در GitHub Release

اگر یک تگ بزنی، installer به‌صورت خودکار ساخته و به Release وصل می‌شود:

```bash
git tag v1.0.0
git push origin v1.0.0
```

## تغییر شماره نسخه

در فایل `.github/workflows/installer.yml` مقدار `APP_VERSION` را عوض کن (فقط عدد مثل `1.1.0`):

```yaml
env:
  APP_VERSION: '1.0.0'
```

## اگر باز خطا داد

مرحله **«Verify publish output»** را در لاگ نگاه کن — لیست کامل فایل‌های پوشه `publish` آنجا چاپ می‌شود. اگر نام exe چیز دیگری بود، مقدار `EXE_NAME` در workflow و `EXENAME` در `setup.nsi` را با همان نام اصلاح کن.

## نکات فنی اینستالر

- نصب **per-user** است (پوشه `%LOCALAPPDATA%\Programs`) — بدون نیاز به دسترسی Administrator و بدون UAC.
- رابط نصاب به‌صورت خودکار روی ویندوز فارسی، **فارسی** نمایش داده می‌شود (زبان دوم: English).
- شورتکات دسکتاپ و Start Menu + Uninstall از بخش Settings ویندوز اضافه می‌شود.
