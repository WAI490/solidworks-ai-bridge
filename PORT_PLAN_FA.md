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

## وضعیت: ۳۸ از ۸۸ پوشش داده شده (بچ ۱، ۲۰ نوامبر ۲۰۲۶)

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

### بچ ۲ — اسکچ و فیچرهای پیشرفته (بعدی)
add_sketch, read_sketch, extrude_sketch, cut_sketch, add_extruded_profile,
add_extruded_profile_on_face, add_boss_on_face, cut_profile,
cut_profile_on_face, cut_offset_pocket, add_extruded_slot, cut_slot,
add_extruded_spline, add_lofted_solid, loft_sketches, add_swept_profile,
add_swept_pipe, swept_region, add_rib, add_full_round, add_hole_on_face,
add_hole_wizard, add_thread, add_text_on_face, reorder_feature,
list_dimensions, set_dimension, list_equations, set_equation,
set_equations, delete_equation, combine_bodies, split_body,
activate_document, list_documents

### بچ ۳ — اسمبلی، دراوینگ و مش
insert_component, delete_component, replace_component, set_component_transform,
list_components, get_assembly_bounding_box, add_mate, delete_mate,
suppress_mate, check_interference, check_motion, make_drawing,
check_printability, compare_with_mesh, slice_mesh
(ابزارهای مش ممکن است به‌جای پورت کامل، معادل ساده‌شده بگیرند.)
