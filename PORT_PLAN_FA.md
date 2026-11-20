# نقشه پورت ۸۸ ابزار hjbaard/solidworks-mcp به پروژه ما

پروژه hjbaard لایسنس MIT دارد؛ پورت ابزارهایش به ادین ما قانونی است با ذکر
منبع (انجام شده در `NOTICE.md`). ابزارهای آن‌ها کد پایتون/COM برای یک سرور
مستقل‌اند و ابزارهای ما C# داخل ادین؛ پس «ایمپورت» یعنی بازنویسی همان
عملیات‌ها و سمنتیک‌ها در C#، با همان فراخوانی‌های API سالیدورک که از
`session.py` آن‌ها خوانده شد (FeatureCut4، FeatureFillet3، FeatureRevolve2،
InsertFeatureShell، InsertMirrorFeature2، FeatureLinearPattern،
FeatureCircularPattern، InsertRefPlane و ...).

پورت در بچ‌های تست‌شده انجام می‌شود: هر بچ اول روی سیستم کاربر بیلد و با یک
قطعه واقعی راستی‌آزمایی می‌شود، بعد بچ بعدی.

## وضعیت: ۷۲ از ۸۸ پوشش داده شده (بچ ۱ + ۲-الف + ۲-ب + ۲-ج + ۲-د، ۲۰ نوامبر ۲۰۲۶) — بچ ۲-د کامل تأیید شد؛ فقط بچ ۳ مانده

### بچ ۱ — هسته مدل‌سازی (✅ تأیید زنده ۲۰۲۶-۱۱-۲۰: بیلد موفق، تست MountingPlate کامل — ۵ کات + فیلت، بدون اسکچ یتیم)
`CommandsFeatures.cs` + ابزار متناظر در سرور MCP و پنل چت:

| ابزار hjbaard | وضعیت ما |
|---|---|
| get_status, add_box, add_cylinder, save_part, save_assembly, open_part, open_assembly, close_part, export, screenshot, rebuild | از قبل بود / alias اضافه شد |
| add_disc, add_cone | ✅ جدید |
| add_extruded_profile_on_plane, cut_profile_through_plane | ✅ جدید |
| add_revolved_profile | ✅ جدید |
| add_hole, add_counterbore_hole | ✅ جدید (روی وجه +Z، مختصات سراسری) |
| add_fillet, add_chamfer | ✅ جدید (انتخاب لبه با قانون: all/x/y/z/top/bottom/ایندکس) |
| add_shell, add_mirror | ✅ جدید |
| add_linear_pattern, add_circular_pattern | ✅ جدید |
| add_plane | ✅ جدید |
| set_material, set_appearance | ✅ جدید |
| list_bodies, list_faces, list_edges, get_bounding_box, measure_distance | ✅ جدید |
| delete_feature, suppress_feature (+ unsuppress_feature اضافه ما) | ✅ جدید |

تفاوت قاب مختصات: قطعات ما روی Front Plane و وسط‌چین روی مبدأ ساخته
می‌شوند (نه گوشه‌چین مثل hjbaard)؛ سوراخ‌ها با مختصات سراسری X/Y روی وجه
بالایی (+Z) زده می‌شوند.

تست قبولی بچ ۱ (MountingPlate با ابزارهای خودمان): مکعب ۱۰۰×۸۰×۸ +
سوراخ Ø16 وسط + چهار سوراخ Ø5 در (±38, ±28) + فیلت R5 روی لبه‌های عمودی
(edges="z") ← حجم مورد انتظار ≈ **61,591.5 mm³**.
✅ نتیجه (۲۰۲۶-۱۱-۲۰): حجم اندازه‌گیری‌شده **61,591.505 mm³**، مرکز جرم
(0, 0, 4)، باندینگ‌باکس دقیقاً 100×80×8 — تست رسماً پاس شد.

### بچ ۲-الف — اسکچ، پروفایل و on-face (✅ تأیید زنده ۲۰۲۶-۱۱-۲۰)
نتیجه تست قبولی: اکسترود دقیقاً 16,000.000 mm³، سوراخ on-face ‏→ 15,497.345،
اسلات ‏→ 14,700.996، باندینگ‌باکس دقیقاً 60×40×10 — بدون هیچ خطا.
`CommandsFeatures2.cs` + وایرینگ در هر سه لایه (بریج، سرور MCP، هر دو کلاینت چت پنل):
add_sketch, read_sketch, extrude_sketch, cut_sketch, add_extruded_profile,
cut_profile, add_extruded_spline, add_hole_on_face, add_boss_on_face,
add_extruded_profile_on_face, cut_profile_on_face, cut_offset_pocket,
add_extruded_slot, cut_slot, list_documents, activate_document

تفاوت‌های آگاهانه با hjbaard: add_sketch زنجیره را با مختصات دقیق می‌کشد
(AddToDB) ولی حل‌کننده قیود آن‌ها را اجرا نمی‌کند (fully_defined=false)؛
corner_radii فقط گوشه‌های محدب؛ extrude_sketch با up_to فقط 'next'؛
ابزارهای on-face بدون from_edges (دایمنشن از لبه‌ها).

تست قبولی ۲-الف (پنل): اسکچ L روی Front با زنجیره ۶ خطی بسته
(0,0)→(60,0)→(60,20)→(20,20)→(20,40)→(0,40)→(0,0)، بعد extrude_sketch
عمق ۱۰ ← انتظار **16,000 mm³**؛ بعد add_hole_on_face قطر ۸ در (30, 10, 10)
روی +z ← ≈ **15,497.3 mm³**؛ بعد cut_slot طول ۱۲، عرض ۵ در (10, 30) ←
≈ **14,701 mm³**.

### بچ ۲-ب — لافت، سوییپ، ریب، فول‌راند (✅ تأیید زنده ۲۰۲۶-۱۱-۲۰ — هر ۵ تست پاس شد)
`CommandsFeatures3.cs` + وایرینگ در هر سه لایه:
add_lofted_solid, loft_sketches, add_swept_profile, add_swept_pipe,
add_rib, add_full_round
(swept_region به بچ ۳ منتقل شد — ابزار اسمبلی/حرکت است، نه پارت.)

تست قبولی ۲-ب (پنج مینی‌تست، هر کدام روی پارت جدید):
۱) add_swept_pipe مسیر (0,0)→(60,0)→(60,40)، شعاع خم ۱۵، قطر ۱۰ ←
طول مسیر ≈ 93.56 و حجم ≈ **7,348.4 mm³**
۲) add_swept_profile مربع ۱۰×۱۰، مسیر (0,0)→(50,0)→(50,30)، شعاع خم ۱۰ ←
≈ **7,570.8 mm³**
۳) add_lofted_solid دو مربع ۴۰×۴۰ و ۲۰×۲۰ در ارتفاع ۰ و ۳۰ ← دقیقاً
**28,000 mm³** (فرمول هرم ناقص)
۴) پروفایل L (تست ۲-الف، 16,000) + add_rib از (20,30) به (40,20)،
سمت (21,21)، ضخامت ۳ در z=5 ← **16,300 mm³**
۵) جعبه 60×40×5 + دیوار 40×6×15 روی وجه بالا + add_full_round در
(0,0,20) روی +z ← width=6 و حجم ≈ **15,445.5 mm³**

✅ نتایج زنده (۲۰۲۶-۱۱-۲۰، پنل NVIDIA nemotron): ۱) سوییپ لوله: طول مسیر
93.5619 و حجم **7,348.338** ‏۲) سوییپ پروفایل: **7,570.796** ‏۳) لافت:
دقیقاً **28,000** (بعد از سخت‌کردن پارسر آرگومان‌ها — مدل آرایه‌های تو در
تو را به شکل‌های دیگری می‌فرستاد؛ RawList/PointsOf/UnwrapArray حالا رشته
JSON، آرایه تخت، آبجکت با کلید عددی و ArrayList را هم قبول می‌کنند)
‏۴) ریب: دقیقاً **16,300** ‏۵) فول‌راند: width=6 و حجم **15,445.487** —
هر پنج تست پاس شد؛ بچ ۲-ب کامل است.

### بچ ۲-ج — هول‌ویزارد، رزوه، متن روی وجه (✅ کامل و تأییدشده زنده ۲۰۲۶-۱۱-۲۰)
نتایج زنده ۲۰۲۶-۱۱-۲۰: کلیرنس M6 دقیق (Ø6.6، حجم 23,657.881، مرکز جرم
(−0.288, −0.217, 5))؛ کانتربور M5 سازگار با ریدبک (5.5 / Ø10×5.4، حجم
23,466.597)؛ tapped ‏cosmetic ‏M6 دقیق (23,803.65)؛ tapped ‏modeled ‏M6
(سوراخ + Thread1 واقعی، 23,771.921)؛ رزوه خارجی M10x1.5 روی میله Ø10
‏(2,356.194 → 2,155.246)؛ رزوه داخلی M10x1.5 در سوراخ Ø8.376
‏(30,897.971 → 30,702.783)؛ متن «A1» حکاکی‌شده (24,000 → 23,969.11،
مساحت متن 20.5933). دو درس فرمولی: سایز ویزارد برای tapped اسمی است
(«M6» نه «M6x1»، EndType عبوری 1) و فرمت گام در اسم کتابخانه رزوه
حتماً یک رقم اعشار می‌خواهد («M6x1.0»).
`CommandsFeatures4.cs` + وایرینگ در هر سه لایه:
add_hole_wizard (کلیرنس ISO 273، کانتربور ISO 4762، کانترسینک ISO 10642 و
رزوه‌دار؛ cosmetic یا modeled)، add_thread (رزوه واقعی با Thread feature،
داخلی/خارجی)، add_text_on_face (حکاکی یا برجسته‌کاری متن روی هر وجه)
نکته فنی: در این اینتراپ، HoleWizard5 با EndType=ThroughAll(1) چیزی
برنمی‌گرداند؛ مقدار درست ThroughAllBoth(9) است (یافته تأییدشده soheil-mp).

تست قبولی ۲-ج (هر بخش روی پارت جدا):
۱) جعبه 60×40×10 + add_hole_wizard کلیرنس M6 فیت normal در (20,15,10)
روبه‌رو +z ← سوراخ Ø6.6، حجم ≈ **23,657.88 mm³** و مرکز جرم ≈ (−0.289, −0.217, 5)
۲) جعبه تازه + کانتربور M5 در (0,0,10) ← حجم با مقادیر hole برگشتی از خود
ابزار (قطر کلیرنس، قطر و عمق کانتربور) باید سازگار باشد
۳) جعبه تازه + tapped ‏M6 ‏cosmetic در (0,0,10) ← مته رزوه Ø5.0، حجم ≈ **23,803.65 mm³**
۴) استوانه r5×h30 ‏(2,356.194) ‏+ add_thread ‏M10x1.5 خارجی در (0,0,30) به
طول ۱۵ ← حجم کم می‌شود و فیچر Thread ساخته می‌شود
۵) جعبه 40×40×20 + سوراخ Ø8.376 عبوری + add_thread ‏M10x1.5 داخلی در
(0,0,20) به طول ۲۰ ← حجم کمی کم می‌شود
۶) جعبه 60×40×10 + add_text_on_face متن «A1» ارتفاع ۸ عمق ۱.۵ حکاکی روی
+z در (−25,−16,10) ← حجم کم می‌شود و text_area_mm2 بزرگ‌تر از صفر است

### بچ ۲-د — ✅ کامل تأیید شد (۲۰ نوامبر ۲۰۲۶)
reorder_feature,
list_dimensions, set_dimension, list_equations, set_equation,
set_equations, delete_equation, combine_bodies, split_body

فایل جدید `CommandsFeatures5.cs`؛ دیسپچر بچ ۲-ج به `ExecutePorted5` می‌افتد.
مرجع: hjbaard (ابعاد session.py:4302، معادلات 4433–4560، لیست ابعاد 4585،
جابه‌جایی 4928، ترکیب/شکافت 5479–5545) + شکل‌های C# تأییدشده‌ی soheil-mp
(ایندکسرهای IEquationMgr، ‏`IDimension.GetType()`، ‏`GetErrorCode2(out bool)`).

- **list_dimensions**: پیمایش فیچرها و زیرفیچرها و DisplayDimensionها؛
  نام `FullName` (فرم `D1@Feature`)، مقدار mm یا درجه (زاویه‌ای وقتی
  `GetType()==1`)، پرچم driving وقتی `DrivenState==2`؛ فیلتر contains.
- **set_dimension**: گارد منفی برای ابعاد خطی؛ چرخه‌ی بنویس–ریبیلد–راستی‌آزمایی
  با یک تلاش مجدد؛ اگر نگرفت، مقدار قبلی برمی‌گردد و دلیل گفته می‌شود
  (معادله‌دار / driven / مقدار ناممکن). ساده‌سازی مستند نسبت به hjbaard:
  بدون هندلینگ علامتِ مختصات نقطه‌ی اسکچ و بدون wrap زاویه‌ی میت.
- **معادلات** (list/set/set‌ها/delete): ‏`AutomaticSolveOrder=true`،
  اعتبارسنجی LHS همه قبل از هر تغییر، جایگزینی درجا بر اساس نام LHS،
  ژورنال + رول‌بک کامل اگر یکی رد شد؛ حذف با نام یا ایندکس.
- **combine_bodies**: ‏`InsertCombineFeature(op, main, [main, ...tools])`
  (add=15903, subtract=15902, common=15901) — آرایه حتماً خودِ main را هم
  دارد. فقط رسپی آرایه‌ای hjbaard؛ واریانت‌های selection-mark پورت نشد.
- **split_body**: ⚠️ رسپی hjbaard ‏(`PreSplitBody/PostSplitBody`) از C# روی
  SW2026 هیچی نساخت (یافته‌ی زنده‌ی soheil-mp، تأییدشده روی ماشین کاربر
  2026-11-20 در تست اول). جایگزینِ تأییدشده: رسپی **Intersect** سویل —
  انتخاب بادی‌ها (SOLIDBODY) و صفحه، ‏`PreIntersect2(false, 0)` و
  ‏`PostIntersect(null, false, true)`؛ قطعه‌ها بادی جدا می‌مانند.
- نتیجه‌ی تست زنده‌ی اول (2026-11-20): تست ۱ (ابعاد) ✅ کامل؛ تست ۲
  (معادلات) ✅ با دو ایراد جزئی که همان شب فیکس شد: نام ابعاد پسوند سند
  داشت (`D1@Boss@Part1.Part`) و با LHS معادله match نمی‌شد — حالا
  list_dimensions نام کوتاه می‌دهد و matchها tolerant شدند و دلیل ردِ
  set_dimension درست «follows the equation» می‌گوید.
- **تأیید کامل (2026-11-20 04:02)**: تست ۲-ب ✅ (دلیل رد دقیقاً
  «follows the equation "D1@Boss-Extrude1" = 10»)؛ split با رسپی
  Intersect ✅ (دو بادی Split[1]/Split[2])؛ combine add ✅ — با صف
  واریانت‌های soheil-mp (مارک ۱/۲ + ‏DispatchWrapper(null) اول صف)؛
  combine subtract ✅ دقیقاً 72,000 (ابزار تمام عرض بود، پس ۲ بادی ماند —
  درست هندسی است)؛ reorder ✅ ‏Pad1 قبل از Cut-Extrude1 و حجم
  62,391.505. بچ ۲-د بسته شد: پوشش **72/88**.
- **reorder_feature**: ‏`ReorderFeature(name, place, 2=swMoveBefore)`؛
  مقصد = زودترینِ فیچر مقصد و اسکچش؛ والدهای رفرنس‌جیومتریِ دیرتر همراهش
  می‌آیند؛ وگرنه restore ترتیب قبلی + خطا با نام والدها.

تست‌های قبولی (همه با عدد دقیق):
۱) ابعاد: باکس 100×80×8 ‏(64,000) → list_dimensions → set_dimension روی
بُعدِ ۸ (ضخامت) به 12 ← **96,000**؛ مقدار منفی (−5) باید رد شود.
۲) معادلات: set_equations با `'"L" = 50'` و
`'"D1@<بُعد ضخامت>" = "L" * 0.2'` ← **80,000**؛ set_equation تکی
`'"L" = 60'` ← **96,000**؛ set_dimension روی همان بُعد باید با دلیل
«follows the equation» رد شود؛ delete_equation هر دو ← set_dimension
به 8 ← **64,000**.
۳) شکافت+ترکیب: باکس 100×60×20 ‏(120,000) → split_body ‏`right` ← ۲ بادی
→ combine_bodies ‏add ← ۱ بادی، **120,000**.
۴) ترکیب تفریقی: باکس 100×60×20 + پروفایل 40×60 با merge=false (بادی دوم
48,000) → combine subtract ← **72,000**، ۱ بادی.
۵) جابه‌جایی: باکس 100×80×8 → سوراخ Ø16 وسط ‏(62,391.505) → پروفایل مربع
30×30 وسط با merge (حفره پر می‌شود ← **64,000**) → reorder فیچرِ پروفایل
به قبل از فیچرِ برش ← **62,391.505**.

### بچ ۳ — اسمبلی، دراوینگ و مش
insert_component, delete_component, replace_component, set_component_transform,
list_components, get_assembly_bounding_box, add_mate, delete_mate,
suppress_mate, check_interference, check_motion, make_drawing,
check_printability, compare_with_mesh, slice_mesh
(ابزارهای مش ممکن است به‌جای پورت کامل، معادل ساده‌شده بگیرند.)
