"""Read-only virtual filesystem over a local VaM installation and its .var packages.

Resolves the asset references found in VaM presets/scenes:
  "Custom/Atom/Person/Textures/x.jpg"           loose file under the VaM root
  "Creator.Package.12:/Custom/.../x.jpg"         file inside a specific package version
  "Creator.Package.latest:/..." / ".min5:/..."   newest / at-least version available locally
  "SELF:/Custom/..."                             file inside the package that contains the preset
  "x.jpg" or "./x.jpg"                           relative to the preset's own folder
Nothing is downloaded, executed or written; packages are opened as zip archives.
"""
import pathlib, re, zipfile
from dataclasses import dataclass, field

VAR_RE = re.compile(r'^(?P<creator>[^.\\/]+)\.(?P<package>[^.\\/]+)\.(?P<version>\d+)$')
REF_RE = re.compile(r'^(?P<creator>[^.:/\\]+)\.(?P<package>[^.:/\\]+)\.(?P<version>\d+|latest|min\d+):/(?P<path>.+)$', re.I)


class ResolveError(Exception):
    pass


DOWNLOAD_SUFFIX = re.compile(r'\s*\(\d+\)$')   # "pkg.5(1).var" / "pkg.5 (2).var" from browsers


def parse_var_name(path):
    """(creator, package, version) from a .var file name, tolerating browser suffixes like '(1)';
    falls back to meta.json creatorName/packageName. Returns None if it cannot be determined."""
    p = pathlib.Path(path)
    stem = DOWNLOAD_SUFFIX.sub('', p.stem)
    m = VAR_RE.match(stem)
    if m:
        return m.group('creator'), m.group('package'), int(m.group('version'))
    try:
        import json
        with zipfile.ZipFile(p) as z:
            meta = json.loads(z.read('meta.json').decode('utf-8-sig'))
        v = re.search(r'(\d+)$', stem)
        if meta.get('creatorName') and meta.get('packageName') and v:
            return meta['creatorName'], meta['packageName'], int(v.group(1))
    except Exception:
        pass
    return None


def canonical_var_name(path):
    n = parse_var_name(path)
    return f'{n[0]}.{n[1]}.{n[2]}.var' if n else None


@dataclass
class Package:
    creator: str
    name: str
    version: int
    path: pathlib.Path
    _zip: zipfile.ZipFile = field(default=None, repr=False)
    _index: dict = field(default=None, repr=False)

    @property
    def id(self):
        return f'{self.creator}.{self.name}.{self.version}'

    def zip(self):
        if self._zip is None:
            self._zip = zipfile.ZipFile(self.path)
            # Case-insensitive index; VaM paths are case-insensitive on Windows.
            self._index = {i.filename.replace('\\', '/').lower(): i for i in self._zip.infolist() if not i.is_dir()}
        return self._zip

    def find(self, inner):
        self.zip()
        return self._index.get(inner.replace('\\', '/').lstrip('/').lower())

    def read(self, inner, limit=512 * 1024 * 1024):
        info = self.find(inner)
        if info is None:
            raise ResolveError(f'{inner} not found in {self.id}')
        if info.file_size > limit:
            raise ResolveError(f'{inner} in {self.id} exceeds {limit} bytes')
        return self.zip().read(info)

    def names(self):
        self.zip()
        return [i.filename for i in self._index.values()]

    def close(self):
        if self._zip:
            self._zip.close(); self._zip = None


@dataclass
class Resolved:
    url: str
    source: str          # 'loose' | package id | 'relative'
    location: str        # file path or package inner path
    data: bytes = None

    def describe(self):
        return f'{self.url} -> {self.source}:{self.location}'


class VaMFileSystem:
    def __init__(self, vam_root=None, extra_package_dirs=()):
        self.root = pathlib.Path(vam_root) if vam_root else None
        self.packages = {}  # (creator.lower(), name.lower()) -> {version: Package}
        dirs = []
        if self.root:
            if not self.root.is_dir():
                raise ResolveError(f'VaM folder not found: {self.root}')
            dirs.append(self.root / 'AddonPackages')
        dirs += [pathlib.Path(d) for d in extra_package_dirs]
        for d in dirs:
            if d.is_dir():
                for f in d.rglob('*.var'):
                    if pathlib.Path(str(f) + '.disabled').exists():
                        continue  # VaM's own "disabled package" marker
                    self.add_package(f)

    def add_package(self, path):
        n = parse_var_name(path)
        if not n:
            return None
        pkg = Package(n[0], n[1], n[2], pathlib.Path(path))
        self.packages.setdefault((pkg.creator.lower(), pkg.name.lower()), {})[pkg.version] = pkg
        return pkg

    def find_package(self, creator, name, version):
        versions = self.packages.get((creator.lower(), name.lower()), {})
        if not versions:
            return None
        v = str(version).lower()
        if v == 'latest':
            return versions[max(versions)]
        if v.startswith('min'):
            ok = [x for x in versions if x >= int(v[3:])]
            return versions[max(ok)] if ok else None
        return versions.get(int(v))

    def package_for_file(self, path):
        m = VAR_RE.match(pathlib.Path(path).stem)
        return self.find_package(m.group('creator'), m.group('package'), m.group('version')) if m else None

    def resolve(self, url, context_package=None, context_dir=None, read=True):
        """Resolve a VaM asset URL to bytes. context_package: Package the referencing file lives in."""
        if not url or not isinstance(url, str):
            raise ResolveError('Empty asset reference')
        u = url.strip().replace('\\', '/')
        if u.upper().startswith('SELF:/'):
            if not context_package:
                raise ResolveError(f'{url}: SELF reference outside a package')
            inner = u[6:]
            if not context_package.find(inner):
                raise ResolveError(f'{url}: file missing inside {context_package.id}')
            return Resolved(url, context_package.id, inner, context_package.read(inner) if read else None)
        m = REF_RE.match(u)
        if m:
            pkg = self.find_package(m.group('creator'), m.group('package'), m.group('version'))
            if not pkg:
                raise ResolveError(f'{url}: package {m.group("creator")}.{m.group("package")}.{m.group("version")} is not installed')
            if not pkg.find(m.group('path')):
                raise ResolveError(f'{url}: file missing inside {pkg.id}')
            return Resolved(url, pkg.id, m.group('path'), pkg.read(m.group('path')) if read else None)
        # Package-relative path (presets inside a VAR reference siblings without a prefix).
        if context_package and context_package.find(u):
            return Resolved(url, context_package.id, u, context_package.read(u) if read else None)
        candidates = []
        if self.root:
            candidates.append(self.root / u)
        if context_dir:
            candidates.append(pathlib.Path(context_dir) / u.lstrip('./'))
        for c in candidates:
            if c.is_file():
                if not self._inside_allowed(c, context_dir):
                    raise ResolveError(f'{url}: path escapes the VaM folder')
                return Resolved(url, 'loose', str(c), c.read_bytes() if read else None)
        raise ResolveError(f'{url}: not found in the VaM folder or installed packages')

    def _inside_allowed(self, path, context_dir):
        p = path.resolve()
        roots = [r.resolve() for r in [self.root, pathlib.Path(context_dir) if context_dir else None] if r]
        return any(p == r or r in p.parents for r in roots)

    def close(self):
        for versions in self.packages.values():
            for p in versions.values():
                p.close()
