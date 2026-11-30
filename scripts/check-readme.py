import pathlib
import re
examples = []
for path in map(pathlib.Path, ('README.md', 'README.uk.md')):
    text = path.read_text(encoding='utf-8')
    examples.append(re.findall(r"^```csharp\n(.*?)^```$", text, flags=re.M | re.S))
    prose = re.sub(r'^\x60\x60\x60[^\n]*\n.*?^\x60\x60\x60\s*$', '', text, flags=re.M | re.S)
    assert not re.search(r'</?[A-Za-z][A-Za-z0-9-]*(?:\s[^>]*)?>', re.sub(r'`[^`\n]*`', '', prose)), path
    links = re.findall(r'\]\(([^)]+)\)', prose)
    assert links and all(link.startswith('https://') for link in links), path
    for link in ('https://sunmeat.dev/support', 'https://www.patreon.com/sunmeat',
                 'https://send.monobank.ua/2YRyvEGWAn',
                 'https://raw.githubusercontent.com/sunmeat/signal/main/docs/signal.png'):
        assert link in links, (path, link)
    assert prose.startswith('!['), path
    print(f'{path}: verified')
expected_examples = [
    pathlib.Path("examples/QuickStart", name).read_text(encoding="utf-8")
    for name in ("Program.cs", "TelegramExample.cs", "RoutingExample.cs", "HostedExample.cs")
]
assert examples[0] == examples[1] == expected_examples
funding = pathlib.Path('.github/FUNDING.yml').read_text()
assert funding.splitlines() == ['patreon: sunmeat', 'custom: https://send.monobank.ua/2YRyvEGWAn']
print('FUNDING.yml: verified')
