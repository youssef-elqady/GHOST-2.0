"""Rebuilds deploy/seed/venue-seed.json from the owner's final operating guide (6 Dec 2026, 01:50 EET).

Rules applied (owner's words, 6 Dec 2026 01:50 through main):
  - every drink carries a complete BOM: its materials with weights plus every serving/packaging item the
    guide's التقديم column says it consumes;
  - sugar is a fixed 5 g on anything hot (including the herbal family, سحلب, هوت شوكليت and hot cider) and on
    the iced tea and iced coffee; no sweetness option, nothing forced on sodas or syrups;
  - a serving material the catalogue does not have is added with no cost;
  - the guide's prep method and quantities are the prep text;
  - the recipes load approved (deduction starts from these numbers).
Nothing here invents a price, a cost or a stock balance.
"""
import json, re
from collections import defaultdict, OrderedDict
from recon import load_guide, fold

SEED = '/home/sandbox/ghost/deploy/seed/venue-seed.json'
MAX_PREP = 4000

# --- serving policy, one entry per distinct التقديم text in the guide -------------------------------------------
SERVING = {
    'كوب بارد وغطاء وشاليمو ومنديل حسب BOM': ['كوب بلاستيك بارد', 'غطاء كوب', 'شاليمو', 'منديل'],
    'كوب ساخن وغطاء ومعلقة ومنديل حسب BOM': ['كوب كرتون وسط', 'غطاء كوب', 'معلقة', 'منديل'],
    'كوب موهيتو بارد + غطاء/شاليمو ومنديل حسب BOM': ['كوب بلاستيك بارد', 'غطاء كوب', 'شاليمو', 'منديل'],
    'كوب ميلك شيك بارد + غطاء وشاليمو؛ كريمة/صوص فقط إذا في BOM': ['كوب بلاستيك بارد', 'غطاء كوب', 'شاليمو', 'منديل'],
    'فنجان القهوة المعتمد + منديل حسب BOM': ['منديل'],
    'كوب ساخن وغطاء ومنديل حسب BOM': ['كوب كرتون وسط', 'غطاء كوب', 'منديل'],
    'كوب/علبة ديزرت ومنديل حسب BOM': ['كوب ديزرت', 'غطاء كوب', 'معلقة', 'منديل'],
    'حسب BOM': ['كوب كرتون وسط', 'غطاء كوب', 'معلقة', 'منديل'],
    'كوب ساخن + التزيين المسجل في BOM': ['كوب كرتون وسط', 'غطاء كوب', 'معلقة', 'منديل'],
    'لا يقدم حاليًا': [],
    'عبوة تقديم/معلقة أو شوكة حسب BOM': ['علبة بلاستيك اندومي', 'معلقة', 'منديل'],
    'حسب المنتج الأساسي': ['كوب بلاستيك بارد', 'غطاء كوب', 'شاليمو', 'منديل'],
    # A closed pack is its own SKU: one unit per sale comes from the product's own stock, never a recipe line.
    'العبوة الأصلية أو كوب وثلج حسب سياسة المكان': [],
}

# Materials the guide's dictionary asks for that the catalogue does not have. سفن أب and صودا ووتر are sellable
# products already and the mojito recipes already draw one can from them, so they are not duplicated here.
NEW_MATERIALS = [
    ('كيس اندومي / نودلز', 'كيس'),
    ('زبادي', 'جرام'),
]

HOT = 'مشروبات ساخنة'
SUGAR = 'سكر أبيض'
SUGAR_G = 5
STOPPED = {'إسپريسو سنجل', 'إسپريسو دابل'}  # espresso stays stopped until the machine exists

SUGAR_REWRITES = [
    (r'والسكر (?:\d+ جم(?: تقريبًا)?|حسب اختيار العميل) إذا كان الصنف محدد الحلاوة\.',
     'والسكر ثابت 5 جم للكوب (قرار صاحب المكان 6 ديسمبر 2026: من غير خيار تحلية).'),
    (r'عند اختيار سادة/على الريحة/مظبوط/زيادة، يجب أن يسجل النظام كمية السكر الفعلية\.',
     'السكر ثابت 5 جم للكوب على كل مشروب سخن (قرار صاحب المكان 6 ديسمبر 2026)؛ مفيش خيار تحلية في الشاشة.'),
    (r'ضع النسكافيه والسكر المختار في الكوب\.', 'ضع النسكافيه والسكر (5 جم ثابتة) في الكوب.'),
    (r'في كوب صغير حط النسكافيه والسكر المختار\.', 'في كوب صغير حط النسكافيه والسكر (5 جم ثابتة).'),
    (r'أضف السكر حسب الاختيار وسجّل كميته بالجرام، وقدّم', 'السكر ثابت 5 جم للكوب، وقدّم'),
    (r'والسكر الاختياري في الخلاط\.', 'في الخلاط.'),
    (r'أضف الفاكهة الموزونة والسيرب أو السكر حسب الوصفة\.', 'أضف الفاكهة الموزونة والسيرب حسب الوصفة.'),
]

def apply_sugar_rule(text):
    for pat, rep in SUGAR_REWRITES:
        text = re.sub(pat, rep, text)
    return text

def clean_method(text):
    text = str(text or '').strip()
    if not text:
        return ''
    steps = [s.strip() for s in text.split('\n') if s.strip()]
    return apply_sugar_rule('\n'.join(steps))

def main():
    g = load_guide(); seed = json.load(open(SEED, encoding='utf-8'), object_pairs_hook=OrderedDict)
    prods = {fold(p['name']): p for p in seed['products']}
    ing = {fold(i['name']): i for i in seed['ingredients']}

    # guide lookups
    serving_by = {fold(r['اسم المنتج']): r['التقديم'] for r in g['products']}
    # The guide marks آيس نسكافيه with the hot-drink serving line, but it is a cold drink in مشروبات باردة.
    serving_by[fold('آيس نسكافيه')] = 'كوب بارد وغطاء وشاليمو ومنديل حسب BOM'
    method_by = {fold(r['وصفات'] if 'وصفات' in r else r['اسم المنتج']): r['طريقة التحضير العملية'] for r in g['recipes']}

    # current recipe lines, in file order
    lines = seed['recipes']
    have = defaultdict(set)
    for r in lines:
        have[fold(r['product'])].add(fold(r['ingredient']))

    added = []           # (product, ingredient, qty, why)
    unknown_pattern = []
    missing_material = []

    def add(product_name, material, qty, why):
        key = fold(product_name); mk = fold(material)
        if mk in have[key]:
            return False
        if mk not in ing and mk not in prods:
            missing_material.append((product_name, material))
            return False
        lines.append(OrderedDict([('product', product_name), ('ingredient', material), ('quantity', qty)]))
        have[key].add(mk)
        added.append((product_name, material, qty, why))
        return True

    # 1) new materials, no cost
    for name, unit in NEW_MATERIALS:
        if fold(name) not in ing and fold(name) not in prods:
            seed['ingredients'].append(OrderedDict([('name', name), ('unit', unit)]))
            ing[fold(name)] = seed['ingredients'][-1]

    # 2) serving items from the guide's التقديم column
    for p in seed['products']:
        k = fold(p['name'])
        pattern = serving_by.get(k)
        if pattern is None:
            unknown_pattern.append(p['name']); continue
        if pattern not in SERVING:
            unknown_pattern.append(p['name']); continue
        for item in SERVING[pattern]:
            add(p['name'], item, 1, 'serving')

    # 3) اندومي: the noodle pack itself was missing from the deduction (guide, correction group 5)
    add('اندومي', 'كيس اندومي / نودلز', 1, 'material')

    # 4) sugar: 5 g on anything hot (owner, 6 Dec 2026 01:50). Iced tea and iced coffee already carry it.
    sugared = []
    for p in seed['products']:
        if p['category'] != HOT or p['name'] in STOPPED:
            continue
        if add(p['name'], SUGAR, SUGAR_G, 'sugar'):
            sugared.append(p['name'])

    # 5) prep text: the guide's method and quantities
    prep_changed = 0
    for p in seed['products']:
        k = fold(p['name'])
        method = clean_method(method_by.get(k))
        if not method:
            continue
        mine = [r for r in lines if fold(r['product']) == k]
        # quantity lines in the ingredient's own unit
        parts = []
        for r in mine:
            u = ing.get(fold(r['ingredient']), {}).get('unit', '')
            parts.append(f"- {r['ingredient']}: {r['quantity']:g} {u}".rstrip())
        serving = serving_by.get(k, '')
        text = (('المقادير لكل كوب:\n' + '\n'.join(parts) + '\n\n') if parts else '') + 'طريقة التحضير:\n' + method
        if serving:
            text += '\n\nالتقديم: ' + str(serving).replace(' حسب BOM', '')
        if len(text) > MAX_PREP:
            text = text[:MAX_PREP - 20] + '…'
        if p.get('prepSteps') != text:
            p['prepSteps'] = text
            prep_changed += 1

    # 6) the seed now ships approved recipes: deduction starts from these numbers
    seed['recipesApproved'] = True
    seed['_note'] = ('بيانات البداية الحقيقية للمكان: 208 منتج من غير أسعار (يسعّرها هو من شاشة المنتجات)، والأجهزة '
                     'الافتراضية من غير أسعار ساعة، وحسابين ستاف، وخامات وتغليف ووصفات كاملة لكل مشروب بكميات دليل '
                     'التشغيل النهائي (6 ديسمبر 2026) وتكلفة صفر لحد تسجيل فواتير التوريد. الوصفات بتحمّل معتمدة عشان '
                     'الخصم يبدأ من الأرقام دي؛ السكر ثابت 5 جم على أي مشروب سخن والشاي والقهوة الباردة، ومن غير أي '
                     'خيار تحلية، ومفيش سكر على الغازيات أو السيربات.')

    with open(SEED, 'w', encoding='utf-8') as f:
        json.dump(seed, f, ensure_ascii=False, indent=2)
        f.write('\n')

    summary = OrderedDict([
        ('products', len(seed['products'])),
        ('ingredients', len(seed['ingredients'])),
        ('recipe_lines', len(seed['recipes'])),
        ('lines_added', len(added)),
        ('lines_added_by_reason', {k: sum(1 for a in added if a[3] == k) for k in ('serving', 'sugar', 'material')}),
        ('products_with_sugar_added', sugared),
        ('prep_texts_changed', prep_changed),
        ('unknown_serving_pattern', unknown_pattern),
        ('missing_material', missing_material),
        ('added', added),
    ])
    json.dump(summary, open('/tmp/guide_changes.json', 'w', encoding='utf-8'), ensure_ascii=False, indent=2)
    print(json.dumps({k: v for k, v in summary.items() if k != 'added'}, ensure_ascii=False, indent=2))

if __name__ == '__main__':
    main()
