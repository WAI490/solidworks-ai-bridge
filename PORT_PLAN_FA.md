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

## وضعیت: ۶۰ از ۸۸ پوشش داده شده (بچ ۱ + ۲-الف + ۲-ب، ۲۰ نوامبر ۲۰۲۶)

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

### بچ ۲-ج و ۲-د — (بعدی)
add_hole_wizard, add_thread, add_text_on_face, reorder_feature,
list_dimensions, set_dimension, list_equations, set_equation,
set_equations, delete_equation, combine_bodies, split_body

### بچ ۳ — اسمبلی، دراوینگ و مش
insert_component, delete_component, replace_component, set_component_transform,
list_components, get_assembly_bounding_box, add_mate, delete_mate,
suppress_mate, check_interference, check_motion, make_drawing,
check_printability, compare_with_mesh, slice_mesh
(ابزارهای مش ممکن است به‌جای پورت کامل، معادل ساده‌شده بگیرند.)
