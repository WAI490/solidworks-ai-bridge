# وصل کردن Gemini به سالیدورک

## چیزی که نمی‌شه (صادقانه)

اپ و سایت `gemini.google.com` بسته‌ست؛ هیچ ابزار لوکالی بهش وصل نمی‌شه.
پس «جمنایی» برای کنترل سالیدورک یعنی یکی از راه‌های زیر — همه روی
کامپیوتر خودت اجرا می‌شن و به ادین SolidWorks AI Bridge وصل می‌شن
(سالیدورک باید باز و ادین فعال باشد).

## راه ۱ — پنل چت داخل سالیدورک (پیشنهاد اصلی)

ساده‌ترین راه: تب «SolidWorks AI Chat» در Task Pane سالیدورک.
ارائه‌دهنده را روی Gemini بگذار، کلید API را بچسبان، Save بزن و بنویس.
بدون ترمینال و بدون نصب اضافه. هر ۸۸ ابزار از همین پنل در دسترس است.

کلید را از Google AI Studio بگیر: `aistudio.google.com` ← Get API key.
کلید را به کسی نده و در هیچ فایلی ننویس؛ پنل آن را فقط در متغیرهای
محیطی کاربر ذخیره می‌کند.

## راه ۲ — Gemini CLI با سرور MCP خودمان

Gemini CLI ابزار رسمی گوگل است و از MCP پشتیبانی می‌کند؛ سرور MCP این
پروژه (`McpServer/server.py`) را به آن وصل می‌کنی:

1. Gemini CLI را نصب کن (نیازمند Node.js):
   ```
   npm install -g @google/gemini-cli
   ```
   - وارنینگ `allowScripts` برای `@github/keytar` و `node-pty` بی‌خطر است (keytar برای
     ذخیره‌ی لاگین گوگل است و با API key لازمش نداریم؛ node-pty ترمینال داخلی خود CLI است،
     نه MCP). اگر لازم شد: `npm install -g --allow-scripts=@github/keytar,node-pty @google/gemini-cli`
   - اگر دستور `gemini` شناخته نشد (`not recognized`)، پوشه‌ی نصب سراسری npm در PATH آن
     سشن نیست. اول ترمینال را ببند و دوباره باز کن؛ اگر باز هم نشد، این بلوک را در PowerShell بزن:
     ```
     $npmPrefix = npm config get prefix
     $env:Path += ";$npmPrefix"
     gemini --version
     ```
     و برای دائمی‌کردنش:
     `[Environment]::SetEnvironmentVariable("Path", [Environment]::GetEnvironmentVariable("Path", "User") + ";$npmPrefix", "User")`
     راه جایگزین فوری: `npx @google/gemini-cli`
2. وابستگی سرور MCP را نصب کن:
   ```
   cd McpServer
   pip install -r requirements.txt
   ```
   (پکیج `mcp` باید نسخه کمتر از ۲ بماند.)
3. فایل تنظیمات `%USERPROFILE%\.gemini\settings.json` را با محتوای
   `gemini_cli_settings.example.json` بساز و مسیر داخلش را با مسیر واقعی
   سیستم خودت عوض کن.
   ⚠️ دام نوت‌پد: فایل باید دقیقاً `settings.json` باشد، نه `settings.json.txt`
   (با `dir %USERPROFILE%\.gemini` چک کن).
4. سالیدورک را با ادین فعال باز کن، بعد در PowerShell:
   ```
   $env:GEMINI_API_KEY = "کلیدت"
   $env:GEMINI_MODEL = "gemini-2.5-flash"
   gemini
   ```
5. داخل CLI اول `/mcp list` — وضعیت درست: `🟢 solidworks — Ready (88 tools)`.

## راه ۳ — چت ترمینالی آماده (Gemini API)

در همین پوشه یک چت ترمینالی هست: `gemini_chat.py`. جمنایی با Function
Calling خودش تصمیم می‌گیرد کدام ابزار سالیدورک را صدا بزند.

1. در PowerShell:
   ```
   $env:GEMINI_API_KEY = "کلیدت"
   cd GeminiClient
   pip install -r requirements.txt
   ```
2. سالیدورک را با ادین فعال باز کن.
3. ```
   python gemini_chat.py
   ```
4. بنویس: «یه مکعب ۵۰ در ۳۰ در ۲۰ بساز»

مدل پیش‌فرض `gemini-2.5-flash` است؛ با متغیر `GEMINI_MODEL` عوض می‌شود.

## سه درس میدانی — حتماً بخوان

- **مدل را قفل کن روی `gemini-2.5-flash`.** حالت Auto به مدل‌های پیش‌نمایش سری Gemini 3
  می‌رود که از اتصال ما خروجی خالی برگرداندند (یک سشن کامل با صفر فراخوانی ابزار).
  با 2.5-flash همان تست فوری جواب داد و قطعه ساخته شد.
- **سهمیه‌ی رایگان:** سقف `gemini-2.5-flash` در پلن رایگان ۲۵۰ هزار توکن ورودی در دقیقه است
  و چون هر قدم تعریف همه‌ی ابزارها را می‌فرستد، ساخت‌های چندمرحله‌ای ممکن است وسط کار ارور
  quota بدهند. راه حل: حدود یک دقیقه صبر و نوشتن `Continue` — کار از همان‌جا ادامه می‌یابد.
- **ترتیب مهم است:** اول سالیدورکِ باز با ادین فعال، بعد CLI یا چت. پیام
  «No running SolidWorks found» یعنی سالیدورک باز نبوده یا سطح دسترسی
  (Run as administrator) دو طرف یکی نیست؛ هم‌سطحشان کن.
- **نکته منطقه‌ای:** API جمنایی ممکن است از IP ایران جواب ندهد. اگر ارور
  region/location گرفتی، از همان مسیری وصل شو که برای بقیه سرویس‌های
  گوگل استفاده می‌کنی.

## یادداشت تاریخی

این پروژه با تست سرور آماده‌ی hjbaard/solidworks-mcp روی همین سیستم شروع
شد (۱۹ نوامبر ۲۰۲۶) و بعد هر ۸۸ ابزارش در ادین خودمان بازپیاده‌سازی شد.
فایل `gemini_cli_settings_hjbaard.example.json` فقط یادگار همان تست است؛
برای استفاده روزانه سرور MCP خودمان را وصل کن.
