# حالت لینک — وصل شدن با آدرس، بدون کانفیگ فایل

پروژه‌های آماده‌ی دیگه (hjbaard و بقیه) فقط حالت stdio دارن: کلاینت باید
سرور رو خودش اجرا کنه و «لینکی» در کار نیست. این سرور یه حالت دوم هم داره:

## لینک لوکال

1. سالیدورک + ادین رو باز کن.
2. `start_link.bat` رو اجرا کن (پنجره رو باز نگه دار).
3. لینک اتصالت اینه:

```
http://localhost:8000/mcp
```

## کجا می‌شه این لینک رو وارد کرد؟

- **Gemini CLI** — توی `%USERPROFILE%\.gemini\settings.json`:
  ```json
  { "mcpServers": { "solidworks": { "httpUrl": "http://localhost:8000/mcp" } } }
  ```
- **Cursor** — Settings → MCP → Add new global MCP server → نوع: `Streamable HTTP` → همین لینک
- **VS Code** — توی `mcp.json`:
  ```json
  { "servers": { "solidworks": { "type": "http", "url": "http://localhost:8000/mcp" } } }
  ```

## لینک عمومی (https) — برای سرویس‌هایی که لوکال قبول نمی‌کنن

بعضی سرویس‌های آنلاین (مثل کانکتورهای ChatGPT) فقط آدرس عمومی https می‌گیرن.
`start_public_link.bat` با یه تونل موقت Cloudflare یه لینک عمومی می‌سازه:

```
https://<کلمات-تصادفی>.trycloudflare.com/mcp
```

نیاز یک‌باره: `winget install --id Cloudflare.cloudflared`

⚠️ **هشدار جدی:** هرکس این لینک عمومی رو داشته باشه می‌تونه سالیدورک تو رو
کنترل کنه. لینک رو با کسی به اشتراک نذار، فقط موقع استفاده تونل رو باز کن
و بعدش هر دو پنجره رو ببند. لینک هر بار عوض می‌شه.

## چی هنوز نمی‌شه

- سایت `gemini.google.com` و اپ ChatGPT هیچ‌کدوم فیلد «وصل شدن با لینک MCP لوکال» ندارن؛
  لینک عمومی هم فقط جایی کار می‌کنه که سرویس، کانکتور MCP سفارشی قبول کنه
  (مثلاً ChatGPT در حالت Developer Mode / Connectors با آدرس https).
