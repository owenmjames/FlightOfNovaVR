from pathlib import Path
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED
import os
root = Path(__file__).resolve().parent
archive = root.parent / 'releases/FlightOfNovaVR-soymonster-0.5.13-OpenXR.zip'
files = [root / 'README.md']
files.extend(root / 'dist' / name for name in (
    'FlightOfNovaVR.dll', 'RadianceCompatibility.dll', 'FoNOpenXR.dll',
    'openxr_loader.dll', 'LICENSE.OpenXR'))
entries = {}
for path in files:
    data = path.read_bytes()
    for encoding in ('utf-8', 'utf-16-le', 'utf-16-be'):
        for marker in (Path.home().name, '/home/', 'users\\', 'openvr_api.dll'):
            if marker.lower().encode(encoding) in data.lower():
                raise ValueError(f'Unexpected identifier in {path.name}')
    entries['BepInEx/plugins/FlightOfNovaVR/' + path.name] = data
with ZipFile(archive, 'w') as out:
    for name, data in entries.items():
        out.writestr(ZipInfo(name), data, compress_type=ZIP_DEFLATED)
with ZipFile(archive) as check:
    assert not check.testzip() and all(check.read(k)==v for k,v in entries.items())
print(archive)
