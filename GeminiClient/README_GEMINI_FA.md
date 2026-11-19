# وصل کردن Gemini به سالیدورک — دو راه

## چیزی که نمی‌شه (صادقانه)

اپ و سایت `gemini.google.com` بسته‌ست؛ هیچ ابزار لوکالی بهش وصل نمی‌شه.
پس «جمنایی» برای کنترل سالیدورک یعنی یکی از این دو راه زیر — هر دو روی کامپیوتر خودت اجرا می‌شن:

## راه ۱ — Gemini API + چت آماده (پیشنهاد اصلی)

یه چت ترمینالی آماده توی همین پوشه هست: `gemini_chat.py`
جمنایی با Function Calling خودش تصمیم می‌گیره کدوم ابزار سالیدورک رو صدا بزنه.

1. از Google AI Studio یه API key رایگان بگیر: `aistudio.google.com` → Get API key
   (کلید رو توی چت نفرست و توی کد هم ننویس؛ فقط متغیر محیطی.)
2. توی PowerShell:
   ```
   $env:GEMINI_API_KEY = "کلیدت"
   cd GeminiClient
   pip install -r requirements.txt
   ```
3. سالیدورک رو با ادین AI Bridge فعال باز کن.
4. ```
   python gemini_chat.py
   ```
5. بنویس: «یه مکعب ۵۰ در ۳۰ در ۲۰ بساز» — جمنایی ابزار رو صدا می‌زنه و قطعه ساخته می‌شه.

مدل پیش‌فرض `gemini-2.5-flash`ـه؛ با متغیر `GEMINI_MODEL` می‌تونی عوضش کنی.

⚠️ نکته منطقه‌ای: API جمنایی گوگل ممکنه از IP ایران جواب نده (محدودیت منطقه‌ای گوگل).
اگه ارور region/location گرفتی، از همون مسیری استفاده کن که برای بقیه سرویس‌های گوگل استفاده می‌کنی.

## راه ۲ — Gemini CLI (ابزار رسمی گوگل، MCPدار) — ✅ مسیر تأییدشده‌ی میدانی

Gemini CLI اوپن‌سورس گوگله و مثل Claude از MCP پشتیبانی می‌کنه؛ یعنی هر سرور MCP
باهاش کار می‌کنه. این راه در ۱۹ نوامبر ۲۰۲۶ روی سیستم واقعی (SW 2026 SP3.2) با سرور
آماده‌ی **hjbaard/solidworks-mcp** سرتاسری تست و تأیید شد — دستور دقیقش:

1. Gemini CLI رو نصب کن (نیازمند Node.js):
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
2. فایل تنظیمات `%USERPROFILE%\.gemini\settings.json`:
   - برای سرور آماده‌ی hjbaard (تأییدشده): محتوای `gemini_cli_settings_hjbaard.example.json`
   - برای سرور MCP خودمان: محتوای `gemini_cli_settings.example.json` (با مسیر واقعی سیستم خودت)
   ⚠️ دام نوت‌پد: فایل باید دقیقاً `settings.json` باشد، نه `settings.json.txt`
   (با `dir %USERPROFILE%\.gemini` چک کن).
3. سالیدورک را باز کن (سرور به SW در حال اجرا وصل می‌شود)، بعد در PowerShell:
   ```
   $env:GEMINI_API_KEY = "کلیدت"
   $env:GEMINI_MODEL = "gemini-2.5-flash"
   gemini
   ```
4. داخل CLI اول `/mcp list` — وضعیت درست: `🟢 solidworks — Ready (88 tools)`.

### سه درس میدانی (۱۹ نوامبر ۲۰۲۶) — حتماً بخوان

- **مدل را قفل کن روی `gemini-2.5-flash`.** حالت Auto به مدل‌های پیش‌نمایش سری Gemini 3
  می‌رود که از این اتصال خروجی خالی برگرداندند: یک سشن ۱۴ دقیقه‌ای با **۰ فراخوانی ابزار** و
  ۹ درخواستِ ۰ توکنی تمام شد. با 2.5-flash همان تست `get_status` فوری جواب داد و قطعه ساخته شد.
- **سهمیه‌ی رایگان:** سقف `gemini-2.5-flash` در پلن رایگان ۲۵۰ هزار توکن ورودی در دقیقه است
  و چون هر قدم تعریف همه‌ی ابزارها را می‌فرستد، ساخت‌های چندمرحله‌ای ممکن است وسط کار ارور
  quota بدهند. راه حل: ~۱ دقیقه صبر و نوشتن `Continue` — کار از همان‌جا ادامه می‌یابد.
- **ترتیب مهم است:** اول سالیدورکِ باز، بعد CLI. پیام «No running SolidWorks found»
  یعنی SW باز نبوده یا سطح دسترسی (Run as administrator) دو طرف یکی نیست.

## فرق دو راه

| | راه ۱: API + gemini_chat | راه ۲: Gemini CLI |
|---|---|---|
| نیاز | API key رایگان AI Studio | لاگین گوگل / API key |
| نصب اضافه | فقط Python | Node.js + خود CLI |
| رابط | چت ساده ترمینالی خودمون | ترمینال کامل ایجنت گوگل |
| پروتکل | Function Calling مستقیم به بریج | MCP (همون سرور نسخه ۱) |
