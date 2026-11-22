Network Diagnostic Monitor — Windows Service host
==================================================

This folder contains the headless Windows Service host of Network
Diagnostic Suite Professional. It keeps monitoring with no user logged
on and serves the full web dashboard (when the dashboard is enabled in
the app settings).

IMPORTANT — the installer does NOT register the service:
The installer runs per-user and cannot register a Windows service.
Registering the service requires elevation. To register it, open an
ELEVATED PowerShell in this folder and run:

    .\install-service.ps1 -PublishDir .

Then start it with:

    Start-Service "Network Diagnostic Monitor"

To remove the service, run uninstall-service.ps1 from an elevated
PowerShell. See the comments at the top of install-service.ps1 for the
service-account caveats (run it under the same user account as the
desktop app so it reads the same settings and database, and so
DPAPI-protected secrets such as the Telegram bot token decrypt).

---

سرویس ویندوز «Network Diagnostic Monitor» در این پوشه قرار دارد و بدون
ورود کاربر، پایش شبکه را ادامه می‌دهد.

توجه: نصب‌کننده این سرویس را ثبت نمی‌کند، چون ثبت سرویس ویندوز به
دسترسی مدیر (elevated) نیاز دارد و نصب‌کننده به‌صورت per-user اجرا
می‌شود. برای ثبت سرویس، یک PowerShell با دسترسی مدیر در همین پوشه باز
کنید و اجرا کنید:

    .\install-service.ps1 -PublishDir .

سپس سرویس را با دستور زیر شروع کنید:

    Start-Service "Network Diagnostic Monitor"

برای حذف سرویس، uninstall-service.ps1 را با دسترسی مدیر اجرا کنید.
