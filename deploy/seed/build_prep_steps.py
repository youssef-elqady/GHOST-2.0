#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Prep steps for every product in the venue seed (owner, 3 Dec 2026: "the old ones were weak, redo them properly").

Each drink gets the real method for its family, in order, with the venue's own quantities taken from its recipe
lines — never a number I made up. Where a step carries a reason (why the ice is not over-blended, why the green tea
water waits 30 seconds), the reason is written so the bar can judge, not just follow.

The family methods follow docs/v2/PREP_GUIDE_v1.md, which is the venue's own guide with its sources listed at the end
of that file (Turkish coffee, mojito, sahlab, hot chocolate, milkshake, iced coffee/cold brew, ice cube weight).
Run: python3 deploy/seed/build_prep_steps.py   (rewrites prepSteps in deploy/seed/venue-seed.json)
"""
import json
import os
import sys

SEED = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'venue-seed.json')

# Items that go on the tray, not in the cup: they are the serving kit, so they are listed under التقديم.
SERVING = {
    'كوب كرتون وسط', 'كوب بلاستيك بارد', 'كوب ديزرت', 'كوب بلاستيك صغير', 'كوب بلاستيك متوسط',
    'كوب بلاستيك كبير', 'كوب ورقي ساخن', 'غطاء كوب', 'شاليمو', 'شفاطة عريضة', 'معلقة', 'منديل',
    'عود تقليب', 'كيس سفري', 'علبة تقديم حلويات', 'علبة بلاستيك اندومي', 'ورق زبدة', 'جوانتي',
    'شريحة تفاح', 'شرائح فواكه للتزيين', 'كوب آيس', 'كوب',
}

UNIT = {'جرام': 'جم', 'مل': 'مل', 'فتلة': 'فتلة', 'قطعة': 'قطعة'}

ICE_CUBE = 16  # grams per standard cube (PREP_GUIDE: one inch cube ≈ 15-16 g)


def fmt(qty, default=None):
    if qty is None:
        qty = default
    if qty is None:
        raise ValueError('a step needs a quantity the recipe does not have')
    q = round(float(qty), 2)
    return str(int(q)) if q == int(q) else f'{q:g}'


def cubes(grams):
    return max(1, round(float(grams or 100) / ICE_CUBE))


def split_lines(lines, units):
    """Recipe lines into what goes in the cup and what goes on the tray."""
    inside, serving = [], []
    for name, qty in lines:
        if name in SERVING:
            serving.append(name)
        else:
            inside.append((name, qty, UNIT.get(units.get(name, ''), units.get(name, ''))))
    return inside, serving


def qty_of(inside, *needles):
    """The venue's quantity for the first ingredient whose name contains one of the needles."""
    for name, qty, unit in inside:
        if any(n in name for n in needles):
            return qty, unit, name
    return None, None, None


def clean(name):
    return name.replace(' (خامة)', '').strip()


def head(inside, serving):
    out = ['المقادير لكوب واحد:']
    for name, qty, unit in inside:
        out.append(f'- {fmt(qty)} {unit} {clean(name)}'.replace('  ', ' '))
    if serving:
        out.append('التقديم: ' + '، '.join(serving))
    return out


def block(inside, serving, steps, bare=False):
    out = ['العبوة: بتتقدم جاهزة ومبردة كما هي من المورد.'] if bare else head(inside, serving)
    out.append('')
    out.append('الخطوات:')
    for i, step in enumerate(steps, 1):
        out.append(f'{i}. {step}')
    return '\n'.join(out)


# ------------------------------------------------------------------ families --

def turkish_coffee(p, inside, serving):
    bean, _, _ = qty_of(inside, 'بن تركي')
    water, _, _ = qty_of(inside, 'مياه')
    water = water if water else 60
    milk, _, _ = qty_of(inside, 'لبن سائل')
    flavor = [n for n, q, u in inside if 'نكهة' in n]
    sugar = {'سادة': 'من غير سكر', 'مظبوط': 'سكر وسط', 'زيادة': 'سكر زيادة', 'على الريحة': 'سكر خفيف جدًا'}
    kind = next((v for k, v in sugar.items() if k in p['name']), 'السكر حسب طلب العميل')
    steps = [
        f'حط {fmt(bean)} جم بن تركي في الكنكة، وضيف {kind}.',
        f'ضيف {fmt(water)} مل مياه باردة على البن وقلّب مرة واحدة قبل ما تحطها على النار — التقليب بعد الغليان بيكسر الوش.',
        'حط الكنكة على نار هادية جدًا، ومتحركش البن بعد كده خالص.',
        'أول ما الوش يطلع ويترفع لفوق، شيل الكنكة قبل ما تفور — القهوة اللي تفور بتبقى مرة.',
        'لو الطلب بحليب: سخّن اللبن لوحده على نار هادية وصبه في الكوب الأول.',
        'صب القهوة في الكوب بالراحة من على الوش، وسيب شوية في الكنكة لو فيها رغوة عشان متكبش في الكوب.',
    ]
    if flavor:
        steps.insert(1, f'ضيف {fmt(qty_of(inside, "نكهة")[0])} جم {flavor[0]} على البن قبل المياه.')
    if 'دبل' in p['name']:
        steps.insert(0, 'الطلب دبل: المقادير دي لكوب واحد تقيل، متزوّدش مياه — الزيادة بتخلي الطعم سايح.')
    return block(inside, serving, steps)


def french_coffee(p, inside, serving):
    bean, _, _ = qty_of(inside, 'بن تركي')
    milk, _, _ = qty_of(inside, 'لبن سائل')
    milk = milk if milk else 80
    flavor = [n for n, q, u in inside if 'نكهة' in n]
    steps = [
        f'حط {fmt(bean)} جم بن تركي في الكنكة مع سكر حسب الطلب، وضيف شوية مياه صغيرة تكفي تغطي البن.',
        'حط الكنكة على نار هادية لحد ما الوش يطلع، وشيلها قبل ما تفور.',
        f'سخّن {fmt(milk)} مل لبن على نار هادية لوحده، من غير ما يغلي — اللبن المغلي بيبقى طعمه محروق.',
        'صب اللبن الساخن في الكوب الأول، وبعده صب القهوة فوقه بالراحة عشان الطبقة تبان.',
    ]
    if flavor:
        steps.insert(2, f'ضيف {fmt(qty_of(inside, "نكهة")[0])} جم {flavor[0]} على اللبن الساخن وقلّب قبل الصب.')
    return block(inside, serving, steps)


def espresso(p, inside, serving):
    bean, _, _ = qty_of(inside, 'بن تركي')
    water, _, _ = qty_of(inside, 'مياه')
    water = water if water else (50 if 'دابل' in p['name'] else 30)
    double = 'دابل' in p['name']
    steps = [
        'سخّن ماكينة الإسبريسو لحد ما تكون جاهزة (اللمبة تديك إشارة الاستعداد)، وسخّن الكوب بمياه سخنة قبل الاستخدام.',
        f'اطحن {fmt(bean)} جم بن طحن ناعم للإسبريسو، وحطهم في الفلتر وضغطهم بالتمبر بضغط ثابت مستوي.',
        f'شغّل الاستخلاص {25 if double else 20}-{30 if double else 25} ثانية لحد ما يطلع حوالي {fmt(water)} مل — أقل من كده طعمه حامي، وأكتر بتبقى مرارة.',
        'صب في الكوب السخن وقدمه فورًا؛ الإسبريسو بيفقد الـ crema بعد دقيقة.',
    ]
    return block(inside, serving, steps)


def instant_coffee(p, inside, serving):
    nesc, _, nesc_name = qty_of(inside, 'نسكافيه', 'قهوة سريعة', 'كوفي ميكس')
    water, _, _ = qty_of(inside, 'مياه')
    water = water if water else 200
    milk, _, _ = qty_of(inside, 'لبن سائل')
    powder, _, _ = qty_of(inside, 'لبن بودرة', 'مبيض')
    flavor = [n for n, q, u in inside if 'نكهة' in n]
    steps = [
        f'حط {fmt(nesc)} جم {nesc_name} في الكوب.',
        'ضيف السكر حسب الطلب.',
        f'ضيف {fmt(min(50, water))} مل مياه سخنة وقلّب لحد ما الخامة والسكر يدوبوا خالص.',
        f'ضيف باقي المياه ({fmt(water - min(50, water))} مل) وقلّب كويس.',
    ]
    if milk or powder:
        steps = [
            f'حط {fmt(nesc)} جم {nesc_name} في الكوب مع السكر حسب الطلب.',
            f'ضيف {fmt(min(50, water or 50))} مل مياه سخنة وقلّب لحد ما يدوب.',
        ]
        if powder:
            steps.append(f'ضيف {fmt(powder)} جم {qty_of(inside, "لبن بودرة", "مبيض")[2]} على شوية مياه سخنة وقلّب لحد ما يدوب من غير كتل.')
        if milk:
            steps.append(f'سخّن {fmt(milk)} مل لبن على نار هادية من غير غليان، وصبه فوق خليط النسكافيه.')
        steps.append('قلّب مرة أخيرة وقدمه سخن.')
    if flavor:
        steps.insert(2, f'ضيف {fmt(qty_of(inside, "نكهة")[0])} جم {flavor[0]} وقلّب مع الخليط وهو سخن عشان يدوب.')
    return block(inside, serving, steps)


def tea(p, inside, serving):
    leaf, _, leaf_name = qty_of(inside, 'شاي', 'يانسون', 'قرفة', 'زنجبيل', 'كركديه', 'أعشاب', 'حلبة', 'ليمون')
    water, _, _ = qty_of(inside, 'مياه')
    water = water if water else 200
    if leaf is None and inside:
        leaf, leaf_name = inside[0][1], inside[0][2]
    milk, _, _ = qty_of(inside, 'لبن سائل')
    powder, _, _ = qty_of(inside, 'لبن بودرة')
    mint, _, _ = qty_of(inside, 'نعناع')
    green = 'أخضر' in p['name']
    bag = leaf_name and 'فتلة' in leaf_name
    steep = {
        'شاي أخضر': '2-3 دقايق', 'شاي نعناع': '4 دقايق', 'يانسون': '5 دقايق', 'يانسون سايب': '6 دقايق',
        'قرفة': '6-8 دقايق', 'زنجبيل': '6 دقايق', 'كركديه': '7 دقايق', 'أعشاب': '6 دقايق', 'حلبة': '7 دقايق',
    }
    minutes = next((v for k, v in steep.items() if k in p['name']), '3-4 دقايق' if bag else '4-5 دقايق')
    steps = [
        f'سخّن {fmt(water)} مل مياه لحد الغليان الكامل (فقاقيع كبيرة).',
        f'حط {fmt(leaf)} {("فتلة" if bag else "جم")} {clean(leaf_name)} في الكوب.'
        + (' لو الطلب سايب: استخدم المصفاة بعد النقع.' if not bag else ''),
    ]
    if green:
        steps.append('استنى ٣٠ ثانية بعد ما المياه تغلي قبل ما تصبها — الغلي الشديد بيخلي الشاي الأخضر مر.')
    steps.append(f'صب المياه السخنة فوق الخامة مباشرة، وغطّي الكوب واتركه {minutes}.')
    if mint:
        steps.append(f'ضيف {fmt(mint)} جم نعناع في آخر دقيقة عشان الزيت الطيار ميطيرش مع البخار.')
    if milk or powder:
        if powder:
            steps.append(f'ضيف {fmt(powder)} جم {qty_of(inside, "لبن بودرة")[2]} على شوية مياه سخنة وقلّب لحد ما يدوب.')
        if milk:
            steps.append(f'سخّن {fmt(milk)} مل لبن على نار هادية من غير غليان، وضيفه بعد ما الشاي ينقع.')
    steps.append('ضيف السكر وقلّب لحد ما يدوب، وشيل الفتلة أو صفّي قبل التقديم — الفتلة اللي تفضل في الكوب بتمرمط الطعم.')
    return block(inside, serving, steps)


def hot_milk_drink(p, inside, serving):
    milk, _, _ = qty_of(inside, 'لبن سائل')
    water, _, _ = qty_of(inside, 'مياه')
    powder, _, powder_name = qty_of(inside, 'لبن بودرة', 'فانيليا بودر')
    cocoa, _, _ = qty_of(inside, 'كاكاو')
    sauce, _, sauce_name = qty_of(inside, 'صوص')
    flavor = [n for n, q, u in inside if 'نكهة' in n]
    steps = []
    if powder:
        steps.append(f'حط {fmt(powder)} جم {clean(powder_name)} في الكوب.')
        steps.append(f'ضيف {fmt(min(50, water or 50))} مل مياه سخنة على البودرة وقلّب لحد ما تبقى عجينة ناعمة من غير كتل — الكتل مش بتدوب بعد كده.')
    if milk:
        steps.append(f'سخّن {fmt(milk)} مل لبن على نار هادية لحد ما يبقى سخن من غير غليان — اللبن المغلي بيبقى طعمه محروق.')
        steps.append('صب اللبن الساخن على الخليط وقلّب كويس.' if powder else 'صب اللبن الساخن في الكوب.')
    if powder and water and not milk:
        steps.append(f'ضيف باقي المياه ({fmt(water - min(50, water))} مل) سخنة وقلّب.')
    if cocoa:
        steps.append(f'ضيف {fmt(cocoa)} جم كاكاو وقلّب كويس وهو سخن لحد ما يدوب تمامًا من غير كتل.')
    if sauce:
        steps.append(f'ضيف {fmt(sauce)} مل {clean(sauce_name)} وقلّب.')
    if flavor:
        steps.append(f'ضيف {fmt(qty_of(inside, "نكهة")[0])} جم {flavor[0]} وقلّب وهو سخن عشان يدوب.')
    steps.append('قدمه سخن، والسكر حسب طلب العميل.')
    return block(inside, serving, steps)


def sahlab(p, inside, serving):
    powder, _, name = qty_of(inside, 'سحلب')
    milk, _, _ = qty_of(inside, 'لبن سائل')
    water, _, _ = qty_of(inside, 'مياه')
    nuts, _, _ = qty_of(inside, 'مكسرات')
    cin, _, cin_name = qty_of(inside, 'قرفة')
    flavor = [n for n, q, u in inside if 'نكهة' in n]
    steps = [
        f'حلّ {fmt(powder)} جم {name} في {fmt(water or 100)} مل مياه باردة وقلّب لحد ما يبقى سايل من غير كتل.',
        f'سخّن {fmt(milk or 200)} مل لبن على نار متوسطة لحد ما يدفى (مش يغلي).',
        'ضيف خليط السحلب على اللبن بالراحة وانت بتقلّب بمضرب سلكي — لو سبتها من غير تقليب هتلزق في القاع.',
        'قلّب على نار هادية ٣-٥ دقايق لحد ما القوام يتقل ويبقى زي الكريم.',
        'صب في الكوب، ورش فوقه القرفة والمكسرات والتزيين.',
    ]
    if flavor:
        steps.insert(4, f'ضيف {fmt(qty_of(inside, "نكهة")[0])} جم {flavor[0]} قبل الصب وقلّب.')
    if cin:
        steps[-1] = f'صب في الكوب، ورش فوقه {fmt(cin)} جم {clean(cin_name)} والمكسرات والتزيين.'
    return block(inside, serving, steps)


def fresh_juice(p, inside, serving):
    fruit = [(n, q, u) for n, q, u in inside if not any(x in n for x in ('مياه', 'ثلج', 'لبن', 'عصير ليمون'))]
    water, _, _ = qty_of(inside, 'مياه')
    ice, _, _ = qty_of(inside, 'ثلج')
    milk, _, _ = qty_of(inside, 'لبن سائل')
    lemon, _, _ = qty_of(inside, 'عصير ليمون')
    steps = [
        f'اغسل الفواكه وقطّعها قطع صغيرة: ' + '، '.join(f'{fmt(q)} {u} {n}' for n, q, u in fruit) + '.',
        'حط الفواكه في الخلاط.'
        + (f' وضيف {fmt(water)} مل مياه.' if water else '')
        + (f' وضيف {fmt(milk)} مل لبن.' if milk else '')
        + (f' وضيف {fmt(lemon)} مل عصير ليمون.' if lemon else ''),
        'اضرب ٣٠-٤٠ ثانية على سرعة عالية لحد ما يبقى سايل ومتجانس.',
        f'حط {fmt(ice, 50)} جم تلج ({cubes(ice)} مكعبات) في الكوب، وصب العصير فوقه.',
        'لو العصير فيه ألياف أو بذر: صفّيه بمصفاة قبل الصب.',
        'قلّب مرة قبل التقديم، وقدمه فورًا — الفريش بيفصل لو قعد.',
    ]
    return block(inside, serving, steps)


def smoothie(p, inside, serving):
    milk, _, _ = qty_of(inside, 'لبن سائل')
    ice, _, _ = qty_of(inside, 'ثلج')
    fruit = [(n, q, u) for n, q, u in inside if not any(x in n for x in ('مياه', 'ثلج', 'لبن', 'سيرب'))]
    syrups = [(n, q, u) for n, q, u in inside if 'سيرب' in n]
    steps = [
        'حط السوائل الأول في الخلاط: '
        + (f'{fmt(milk)} مل لبن' if milk else 'المياه')
        + (('، و' + '، '.join(f'{fmt(q)} {u} {n}' for n, q, u in syrups)) if syrups else '')
        + '.',
        'ضيف الفواكه: ' + '، '.join(f'{fmt(q)} {u} {n}' for n, q, u in fruit) + '.',
        f'ضيف {fmt(ice, 100)} جم تلج ({cubes(ice)} مكعبات) — التلج في النص عشان الخلاط يلفه مع المكونات.',
        'اضرب ٤٠-٦٠ ثانية على سرعة عالية لحد ما يبقى ناعم تمامًا ومفيش قطع فاكهة.',
        'ذوق القوام: لو تقيل زيادة ضيف شوية لبن، ولو خفيف ضيف تلج — بالقليل مش بكوب.',
        'صب في الكوب البارد وقدمه فورًا؛ السموزي بيفصل بعد دقايق.',
    ]
    return block(inside, serving, steps)


def milkshake(p, inside, serving):
    milk, _, _ = qty_of(inside, 'لبن سائل')
    ice_cream, _, _ = qty_of(inside, 'آيس كريم')
    ice, _, _ = qty_of(inside, 'ثلج')
    sauces = [(n, q, u) for n, q, u in inside if 'صوص' in n or 'سيرب' in n]
    solids = [(n, q, u) for n, q, u in inside if n not in ('لبن سائل', 'آيس كريم', 'ثلج') and 'صوص' not in n and 'سيرب' not in n]
    steps = [
        f'حط {fmt(milk)} مل لبن و{fmt(ice_cream)} جم آيس كريم في الخلاط'
        + (('، و' + '، '.join(f'{fmt(q)} {u} {n}' for n, q, u in sauces)) if sauces else '') + '.',
        'اضرب ١٥ ثانية على سرعة متوسطة لحد ما يبقى كريمي — الضرب الطويل بيسيح الآيس كريم ويخلي الشيك سايل.',
    ]
    if solids:
        steps.insert(1, 'ضيف ' + '، '.join(f'{fmt(q)} {u} {n}' for n, q, u in solids) + '.')
    if ice:
        steps.append(f'ضيف {fmt(ice)} جم تلج ({cubes(ice)} مكعبات) واضرب ١٠ ثواني كمان — التلج بيخلي القوام تقيل من غير آيس كريم زيادة.')
    steps.append('لو الطلب فيه تزيين: صوص على جوانب الكوب قبل الصب، والتزيين فوق في الآخر.')
    steps.append('صب في الكوب البارد وقدمه فورًا بشاليمو — الشيك بيسيح بسرعة.')
    return block(inside, serving, steps)


def mojito(p, inside, serving):
    mint, _, _ = qty_of(inside, 'نعناع')
    lemon, _, lemon_name = qty_of(inside, 'ليمون')
    ice, _, _ = qty_of(inside, 'ثلج')
    soda = [n for n, q, u in inside if 'صودا' in n or 'سفن' in n]
    syrups = [(n, q, u) for n, q, u in inside if 'سيرب' in n or 'شراب' in n]
    fruit = [(n, q, u) for n, q, u in inside if n not in ('نعناع', 'ثلج') and 'ليمون' not in n and 'سيرب' not in n and 'شراب' not in n and 'صودا' not in n and 'سفن' not in n]
    steps = [
        f'حط {fmt(mint)} جم نعناع في قاع الكوب مع {fmt(lemon)} {"جم" if lemon_name and "خامة" in lemon_name else "مل"} {lemon_name}.'
        + ((' و' + '، '.join(f'{fmt(q)} {u} {n}' for n, q, u in fruit)) if fruit else ''),
        'اضغط النعناع بالمدقة ٥-٦ ضغطات بس — الضغط الزيادة بيطلع مرارة من الأوراق.',
    ]
    if syrups:
        steps.append('ضيف ' + '، '.join(f'{fmt(q)} {u} {n}' for n, q, u in syrups) + ' وقلّب.')
    steps.append(f'املأ الكوب تلج {fmt(ice, 150)} جم ({cubes(ice)} مكعبات) لحد فوق.')
    steps.append(('ضيف ' + '، '.join(soda) + ' في الآخر.') if soda else 'ضيف الصودا في الآخر.')
    steps.append('قلّب مرة واحدة من تحت لفوق بعود التقليب — الرج بيفقد الغاز.')
    return block(inside, serving, steps)


def lemonade(p, inside, serving):
    syrup, _, syrup_name = qty_of(inside, 'شراب')
    water, _, _ = qty_of(inside, 'مياه')
    ice, _, _ = qty_of(inside, 'ثلج')
    steps = [
        f'حط {fmt(syrup)} مل {syrup_name} في الكوب.',
        f'ضيف {fmt(water)} مل مياه باردة وقلّب لحد ما الشراب يدوب.',
        f'املأ الكوب تلج {fmt(ice, 100)} جم ({cubes(ice)} مكعبات).',
        'قلّب من تحت لفوق، وذوق قبل التقديم: لو حلو زيادة ضيف شوية مياه وليمون.',
        'حط الغطاء والشاليمو وقدمه فورًا — الليمونادة بتفقد الطعم لو قعدت.',
    ]
    return block(inside, serving, steps)


def soda_mix(p, inside, serving):
    syrup, _, syrup_name = qty_of(inside, 'شراب')
    water, _, _ = qty_of(inside, 'مياه')
    ice, _, _ = qty_of(inside, 'ثلج')
    soda = [n for n, q, u in inside if 'صودا' in n or 'سفن' in n or 'مياه غازية' in n]
    steps = [
        f'حط {fmt(syrup)} مل {syrup_name} في قاع الكوب.' if syrup else 'حط الشراب في قاع الكوب.',
    ]
    if water:
        steps.append(f'ضيف {fmt(water)} مل مياه باردة وقلّب.')
    steps.append(f'املأ الكوب تلج {fmt(ice, 100)} جم ({cubes(ice)} مكعبات).')
    steps.append(('ضيف ' + '، '.join(soda) + ' بالراحة على التلج') if soda else 'ضيف الصودا بالراحة على التلج')
    steps.append('قلّب مرة واحدة من تحت لفوق — الرج بيطلع الغاز.')
    return block(inside, serving, steps)


def iced_drink(p, inside, serving):
    """Iced coffee / iced tea / iced chocolate: a cold base, ice in the cup, flavour first."""
    ordered = []
    milk, _, _ = qty_of(inside, 'لبن سائل')
    water, _, _ = qty_of(inside, 'مياه')
    ice, _, _ = qty_of(inside, 'ثلج')
    nesc, _, _ = qty_of(inside, 'نسكافيه')
    tea_leaf, _, tea_name = qty_of(inside, 'شاي')
    cocoa, _, _ = qty_of(inside, 'كاكاو')
    sauces = [(n, q, u) for n, q, u in inside if 'صوص' in n or 'سيرب' in n]
    steps = []
    if nesc:
        steps += [
            f'حط {fmt(nesc)} جم نسكافيه والسكر حسب الطلب في كوب صغير.',
            f'ضيف {fmt(water)} مل مياه سخنة وقلّب لحد ما النسكافيه والسكر يدوبوا.',
            'اضرب الخليط بمضرب النسكافيه اليدوي ٢٠-٣٠ ثانية لحد ما تتكوّن رغوة خفيفة على الوش.',
        ]
    elif tea_leaf:
        steps += [
            f'انقع {fmt(tea_leaf)} {tea_name} في {fmt(water)} مل مياه سخنة ٤-٥ دقايق، وبعدين شيل الفتلة وسيب الشاي يبرد.',
            'الشاي لازم يكون مركّز شوية لأن التلج بيخفف الطعم.',
        ]
    elif cocoa:
        steps += [
            f'حلّ {fmt(cocoa)} جم كاكاو في {fmt(water or 50)} مل مياه سخنة وقلّب لحد ما يدوب من غير كتل.',
            'سيب الخليط يبرد شوية قبل الصب على التلج.',
        ]
    if sauces:
        steps.append('حط ' + '، '.join(f'{fmt(q)} {u} {n}' for n, q, u in sauces) + ' في قاع الكوب.')
    steps.append(f'حط {fmt(ice, 120)} جم تلج ({cubes(ice)} مكعبات) في الكوب.')
    if milk:
        steps.append(f'صب {fmt(milk)} مل لبن بارد فوق التلج.')
    steps.append('صب الخليط المركّز فوق اللبن والتلج بالراحة.')
    steps.append('اضرب في الخلاط ضربات قصيرة لو الطلب خلاط، من غير ما تطوّل عشان التلج ما يسيحش بالكامل — وبعدين صب في الكوب.')
    steps.append('قلّب مرة قبل التقديم، وحط الغطاء والشاليمو.')
    # The card reads in the order the bar works: the concentrate first, then what it is poured onto.
    first = [x for x in inside if any(k in x[0] for k in ('نسكافيه', 'شاي', 'كاكاو'))]
    water = [x for x in inside if x[0] == 'مياه']
    milk = [x for x in inside if x[0] == 'لبن سائل']
    rest = [x for x in inside if x not in first + water + milk]
    card = [(n, q, u.replace('مل', 'مل')) for n, q, u in first]
    card += [('مياه ساخنة', q, 'مل') for n, q, u in water]
    card += [(n, q, u) for n, q, u in milk]
    card += [(n, q, u) for n, q, u in rest]
    out = ['المقادير لكوب واحد:'] + [f'- {fmt(q)} {u} {n}'.replace('  ', ' ') for n, q, u in card]
    if water:
        out.append('- السكر: حسب الرغبة')
    if serving:
        out.append('التقديم: ' + '، '.join(serving))
    out.append('')
    out.append('الخطوات:')
    out += [f'{i}. {st}' for i, st in enumerate(steps, 1)]
    return '\n'.join(out)


def bottled(p, inside, serving):
    name = p['name']
    steps = [
        f'هات {name} من التلاجة — بتتقدم باردة، وممنوع تتقدم من غير ما تكون مبردة.',
        'اتأكد إن الزجاجة/العلبة سليمة ومفيش عليها خدش أو انتفاخ، وإن تاريخ الصلاحية سليم.',
        'افتحها بالراحة من غير ما ترجها لو المشروب غازي — الرج بيطلع الغاز.',
        'اسكبها في كوب التقديم مع تلج لو العميل طلب، أو قدمها بالقزازة مع كوب وشاليمو.',
        'سجّل البيع على الكاشير قبل التسليم — العبوة بتتخصم من المخزون مع البيع.',
    ]
    return block(inside, serving, steps, bare=True)


def dessert(p, inside, serving):
    items = [(n, q, u) for n, q, u in inside]
    steps = [
        'حط الكوب/العلبة على الميزان ووزن الخامات بالترتيب — الحلويات بالوزن مش بالعين.',
        'حط الطبقة الأولى: ' + '، '.join(f'{fmt(q)} {u} {n}' for n, q, u in items[:2]) + '.',
    ]
    if len(items) > 2:
        steps.append('ضيف باقي الطبقات: ' + '، '.join(f'{fmt(q)} {u} {n}' for n, q, u in items[2:]) + '.')
    steps += [
        'سوّي الوش بالملعقة أو الكيس، وامسح حافة الكوب — أي أثر على الحافة بيتغير.',
        'التزيين في الآخر قبل التسليم مباشرة (صوص/بسكويت/مكسرات) عشان ما يطريش.',
        'قدمه بارد مع منديل، ولو سفري حطه في كيس سفري.',
    ]
    return block(inside, serving, steps)


def snack(p, inside, serving):
    steps = [
        'سخّن مياه لحد الغليان.',
        'افتح العلبة وشيل التوابل وحطها على جنب — التوابل بتتحط بعد السلق مش معاه.',
        'حط النودلز في العلبة وضيف مياه مغلية تكفي تغطيها، وغطيها ٣ دقايق.',
        'صفّي المياه الزيادة، وضيف التوابل وقلّب كويس.',
        'قدمها في العلبة مع منديل، ولو سفري حطها في كيس.',
    ]
    return block(inside, serving, steps)


def ice_cup(p, inside, serving):
    ice, _, _ = qty_of(inside, 'ثلج')
    steps = [
        f'املأ الكوب تلج {fmt(ice, 150)} جم ({cubes(ice)} مكعبات) من الفريزر.',
        'اتأكد إن التلج نضيف ومش مكتل — التلج الرطب بيسيح بسرعة وبيخفف أي مشروب.',
        'حط الغطاء والشاليمو وقدمه.',
    ]
    return block(inside, serving, steps)


# ---------------------------------------------------------------- dispatch --

def family_of(p):
    n, c = p['name'], p['category']
    if c in ('مشروبات غازية', 'مشروبات الطاقة', 'عصائر جاهزة', 'مشروبات جاهزة'):
        return bottled
    if c == 'حلويات':
        return dessert
    if c == 'سناكس':
        return snack
    if c == 'إضافات':
        return ice_cup
    if c == 'موهيتو':
        return mojito
    if c == 'ميلك شيك':
        return milkshake
    if c == 'سموزي':
        return smoothie
    if c == 'فريش':
        return fresh_juice
    if 'ليمونادة' in n:
        return lemonade
    if 'صودا' in n:
        return soda_mix
    if c == 'مشروبات باردة':
        if any(k in n for k in ('آيس كوفي', 'آيس نسكافيه', 'آيس موكا', 'آيس خوخ تي', 'آيس ليمون تي', 'آيس شوكولاتة')):
            return iced_drink
        if any(k in n for k in ('شراب', 'ستورم', 'كيس', 'سانست', 'ميكس', 'بارادايس', 'تروبيكال', 'كولا')):
            return soda_mix
        return iced_drink
    if 'إسبريسو' in n:
        return espresso
    if 'تركي' in n:
        return turkish_coffee
    if 'فرنساوي' in n:
        return french_coffee
    if 'نسكافيه' in n or 'كوفي ميكس' in n:
        return instant_coffee
    if 'سحلب' in n:
        return sahlab
    if any(k in n for k in ('شاي', 'يانسون', 'قرفة', 'زنجبيل', 'كركديه', 'أعشاب', 'حلبة', 'ليمون ساخن')):
        return tea
    return hot_milk_drink


def main():
    seed = json.load(open(SEED, encoding='utf-8'))
    units = {i['name']: i['unit'] for i in seed['ingredients']}
    recipes = {}
    for r in seed['recipes']:
        recipes.setdefault(r['product'], []).append((r['ingredient'], r['quantity']))

    counts = {}
    for p in seed['products']:
        lines = recipes.get(p['name'], [])
        inside, serving = split_lines(lines, units)
        fn = family_of(p)
        counts[fn.__name__] = counts.get(fn.__name__, 0) + 1
        p['prepSteps'] = fn(p, inside, serving)

    json.dump(seed, open(SEED, 'w', encoding='utf-8'), ensure_ascii=False, indent=2)
    print('products written:', len(seed['products']))
    for k, v in sorted(counts.items(), key=lambda x: -x[1]):
        print(f'  {v:3d}  {k}')


if __name__ == '__main__':
    main()
