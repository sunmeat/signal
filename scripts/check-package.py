import pathlib
import sys
import xml.etree.ElementTree as ET
import zipfile

path = pathlib.Path(sys.argv[1]) / 'Sunmeat.Signal.1.0.0.nupkg'
frameworks = range(8, 12)
with zipfile.ZipFile(path) as package:
    expected = {'README.md', 'README.uk.md', 'signal.png'}
    expected.update(f'lib/net{version}.0/Sunmeat.Signal.dll' for version in frameworks)
    assert expected <= set(package.namelist()), expected - set(package.namelist())
    metadata = ET.fromstring(package.read('Sunmeat.Signal.nuspec')).find('{*}metadata')
    for key, value in {'id': 'Sunmeat.Signal', 'version': '1.0.0', 'readme': 'README.md',
                       'license': 'MIT', 'icon': 'signal.png', 'authors': 'Олександр Загоруйко'}.items():
        assert metadata.findtext('{*}' + key) == value, key
    dependency_ids = {item.get('id') for item in metadata.findall('.//{*}dependency')}
    assert dependency_ids == set()
    assert package.testzip() is None
print(f'{path}: verified')
with zipfile.ZipFile(path.with_suffix('.snupkg')) as package:
    assert all(f'lib/net{version}.0/Sunmeat.Signal.pdb' in package.namelist() for version in frameworks)
    assert package.testzip() is None
print(f'{path.with_suffix(".snupkg")}: verified')

for suffix, dependency in (
    ('Persistence.Sqlite', 'Microsoft.Data.Sqlite'),
    ('Extensions.DependencyInjection', 'Microsoft.Extensions.DependencyInjection.Abstractions'),
):
    name = f'Sunmeat.Signal.{suffix}'
    path = pathlib.Path(sys.argv[1]) / f'{name}.1.0.0.nupkg'
    with zipfile.ZipFile(path) as package:
        assert {'README.md', 'signal.png'} <= set(package.namelist())
        metadata = ET.fromstring(package.read(f'{name}.nuspec')).find('{*}metadata')
        assert metadata.findtext('{*}id') == name
        assert metadata.findtext('{*}version') == '1.0.0'
        deps = {item.get('id') for item in metadata.findall('.//{*}dependency')}
        expected_deps = {'Sunmeat.Signal', dependency}
        if suffix == 'Extensions.DependencyInjection':
            expected_deps.add('Microsoft.Extensions.Hosting.Abstractions')
        assert deps == expected_deps, deps
        assert all(f'lib/net{version}.0/{name}.dll' in package.namelist() for version in frameworks)
        assert package.testzip() is None
    print(f'{path}: verified')
