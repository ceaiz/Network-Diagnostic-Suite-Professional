# ساخت و انتشار اینستالر (نسخه ۱.۵.۱ به بعد)

از نسخه ۱.۵.۱ شماره نسخه فقط در **یک فایل** نگه داشته می‌شود و بقیه از همان‌جا خوانده می‌شود.

## شماره نسخه از کجا می‌آید؟

- منبع اصلی: `Directory.Build.props` → خط `<Version>X.Y.Z</Version>`
- workflow `installer.yml` نسخه را از **تگ push شده** می‌گیرد (`vX.Y.Z` → `X.Y.Z`) و اگر با
  `Directory.Build.props` نخواند، **build را عمداً خطا می‌دهد**.
- اگر workflow را دستی (Run workflow) اجرا کنی، همان نسخه‌ی `Directory.Build.props` استفاده می‌شود.
- `setup.nsi` نسخه را از CI می‌گیرد (`-DAPPVERSION=...`)؛ مقدار `0.0.0-local` فقط برای build های
  محلیِ بدون تگ است.

## مراحل انتشار

```bash
# 1) نسخه را در Directory.Build.props عوض کن
# 2) CHANGELOG.md و README.md را به‌روز کن
# 3) تگ بزن و push کن
git tag -a vX.Y.Z -m "X.Y.Z"
git push origin vX.Y.Z
```

workflow به‌صورت خودکار: restore → build → **dotnet test** → publish → NSIS → ساخت **SHA-256** →
اتصال به GitHub Release.

## فایل‌های خروجی Release

```
NetworkDiagnosticSuite-Setup-X.Y.Z.exe
NetworkDiagnosticSuite-Setup-X.Y.Z.exe.sha256
```

چک‌سام را می‌توانی محلی بررسی کنی:

```bat
certutil -hashfile NetworkDiagnosticSuite-Setup-X.Y.Z.exe SHA256
type NetworkDiagnosticSuite-Setup-X.Y.Z.exe.sha256
```

## جزئیات فنی

- مسیر قراردادی: workflow با `--output publish` در ریشه ریپو خروجی می‌گذارد؛ `setup.nsi` همان
  را از `..\publish\` می‌خواند. مرحله **«Verify publish output»** اگر exe نباشد با پیام واضح fail می‌کند.
- نام فایل نصاب در NSIS، workflow و مستندات یکسان است: `NetworkDiagnosticSuite-Setup-<نسخه>.exe`
- زبان پیش‌فرض نصاب **English** است (زبان دوم: Farsi در دیالوگ انتخاب زبان).
- نصب per-user است (`%LOCALAPPDATA%\Programs`) — بدون Administrator و بدون UAC.
- CI روی هر push/PR هم اجرا می‌شود (`ci.yml`): build + تست روی ویندوز و اجرای پروژه‌های تست
  غیر-GUI روی لینوکس + بررسی پکیج‌های آسیب‌پذیر (High/Critical باعث fail می‌شود).

## اگر خطا داد

- خطای «Version mismatch»: تگ را با `Directory.Build.props` هماهنگ کن.
- مرحله «Verify publish output» را در لاگ ببین — لیست کامل پوشه publish آنجا چاپ می‌شود.
