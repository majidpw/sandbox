"""Official VaM Hub client: finds and downloads a look's missing dependency packages.

- Uses the Hub's package API (POST https://hub.virtamate.com/citizenx/api.php, action findPackages),
  the same lookup VaM's own Hub browser performs. Only packages the Hub itself serves are downloaded
  (free, hub-hosted); anything else (paid, Patreon-only, removed) is reported for manual download.
- Downloads are behind the Hub's adult-content notice. They are only attempted after the user has
  personally confirmed that notice in the converter (age 18+ / agreement); the converter then sends
  the same consent cookie the Hub's "I Agree" button sets. It never confirms on the user's behalf.
- Every file is checked (name pattern, size, valid zip with meta.json) and written atomically into
  <VaM>/AddonPackages/QuestSandboxDownloads/. Dependencies of dependencies are resolved recursively.
"""
import http.client, json, os, pathlib, re, socket, ssl, tempfile, time, urllib.error, urllib.request, zipfile

from .vamfs import VAR_RE, REF_RE

HUB = 'https://hub.virtamate.com'
API = '/citizenx/api.php'
CONSENT_COOKIE = 'vamhubconsent=yes'
SUBFOLDER = 'QuestSandboxDownloads'
MAX_PACKAGE_BYTES = 4 * 1024 ** 3
SAFE_FILE = re.compile(r'^[A-Za-z0-9_\-\.\' ()&+]+\.\d+\.var$')


class HubError(Exception):
    pass


def parse_dependency(ref):
    """'Creator.Package.12' / '.latest' / '.min3' -> (creator, package, version-string)."""
    m = re.match(r'^(?P<c>[^.]+)\.(?P<p>.+)\.(?P<v>\d+|latest|min\d+)$', ref, re.I)
    if not m:
        raise HubError(f'Unrecognised dependency reference: {ref}')
    return m.group('c'), m.group('p'), m.group('v').lower()


# Default proxy for Hub requests: none, unless the QS_HUB_PROXY environment variable is set on this PC
# (e.g. setx QS_HUB_PROXY http://host:port). Users can also type one in the GUI Proxy field (remembered)
# or pass vam-auto --proxy.
DEFAULT_PROXY = os.environ.get('QS_HUB_PROXY', '').strip()


def normalize_proxy(proxy):
    """'' / None -> None; 'host:port' -> 'http://host:port'; validates scheme, host and port."""
    proxy = (proxy or '').strip()
    if not proxy:
        return None
    if '://' not in proxy:
        proxy = 'http://' + proxy
    from urllib.parse import urlsplit
    u = urlsplit(proxy)
    if u.scheme not in ('http', 'https') or not u.hostname:
        raise HubError(f'Proxy must look like http://host:port (got {redact(proxy)})')
    try:
        u.port
    except ValueError:
        raise HubError(f'Proxy port is not a number: {redact(proxy)}')
    return proxy


def redact(proxy):
    """Hides a password in proxy URLs for logs and reports."""
    return re.sub(r'//([^:/@]+):[^@/]*@', r'//\1:***@', proxy or '')


class HubClient:
    def __init__(self, base_url=HUB, consent=False, timeout=60, user_agent='QuestSandbox-ModelConverter', proxy=None):
        self.base = base_url.rstrip('/'); self.consent = consent; self.timeout = timeout; self.ua = user_agent
        self.ctx = ssl.create_default_context()
        # Optional HTTP(S) proxy, e.g. http://proxy.example:8080 or http://user:pass@host:port.
        # Without one, the system/HTTPS_PROXY settings apply as usual.
        self.proxy = normalize_proxy(proxy)
        handlers = [urllib.request.HTTPSHandler(context=self.ctx)]
        if self.proxy:
            handlers.append(urllib.request.ProxyHandler({'http': self.proxy, 'https': self.proxy}))
        self.opener = urllib.request.build_opener(*handlers)
        self.attempts = 4; self.backoff = 2.0; self.download_attempts = 6

    def _request(self, url, data=None, headers=None):
        h = {'User-Agent': self.ua}
        if self.consent:
            h['Cookie'] = CONSENT_COOKIE
        h.update(headers or {})
        req = urllib.request.Request(url, data=data, headers=h, method='POST' if data is not None else 'GET')
        # Retries network-level failures (connection reset/refused, timeouts); HTTP errors are not retried.
        for attempt in range(self.attempts):
            try:
                return self.opener.open(req, timeout=self.timeout)
            except urllib.error.HTTPError:
                raise
            except (urllib.error.URLError, ConnectionError, socket.timeout, TimeoutError) as e:
                if attempt + 1 >= self.attempts:
                    via = f' via proxy {redact(self.proxy)}' if self.proxy else ''
                    raise HubError(f'Cannot reach {self.base}{via} after {self.attempts} attempts ({getattr(e, "reason", e)}). '
                                   'A "connection reset/forcibly closed" error usually means the Hub is blocked on this network '
                                   '(ISP, firewall or antivirus web filter). Try a VPN, or download the missing packages in a browser '
                                   'from the Hub and put them in VaM\'s AddonPackages folder, then convert again.') from e
                time.sleep(self.backoff * (2 ** attempt))

    def find_packages(self, refs):
        """Returns {query_ref: info or None}. '.latest'/'.minN' are queried without a version (Hub returns its newest)."""
        if not refs:
            return {}
        query = {}
        for r in refs:
            c, p, v = parse_dependency(r)
            query[r] = f'{c}.{p}' if not v.isdigit() else r
        body = json.dumps({'source': 'VaM', 'action': 'findPackages', 'packages': ','.join(sorted(set(query.values())))}).encode()
        with self._request(self.base + API, data=body, headers={'Content-Type': 'application/json'}) as resp:
            payload = json.loads(resp.read().decode('utf-8'))
        found = payload.get('packages', {}) or {}
        out = {}
        for r, q in query.items():
            info = found.get(q)
            ok = isinstance(info, dict) and info.get('downloadUrl') not in (None, 'null', '') and info.get('filename') not in (None, 'null')
            if ok:
                c, p, v = parse_dependency(r)
                fv = VAR_RE.match(pathlib.Path(info['filename']).stem)
                if v.startswith('min') and fv and int(fv.group('version')) < int(v[3:]):
                    ok = False
            out[r] = info if ok else None
        return out

    def download(self, info, folder, progress=None):
        name = info['filename']
        if not SAFE_FILE.match(name) or '/' in name or '\\' in name:
            raise HubError(f'Refusing unsafe file name from Hub: {name}')
        url = info['downloadUrl'].replace('\\/', '/')
        if not url.startswith(self.base + '/'):
            raise HubError(f'Refusing download outside the Hub: {url}')
        if not self.consent:
            raise HubError('Hub downloads need your confirmation of the Hub adult-content notice (18+).')
        expected = int(info['file_size']) if str(info.get('file_size', '')).isdigit() else None
        if expected and expected > MAX_PACKAGE_BYTES:
            raise HubError(f'{name} is larger than 4 GB')
        folder = pathlib.Path(folder); folder.mkdir(parents=True, exist_ok=True)
        clean_partials(folder)
        fd, tmp = tempfile.mkstemp(suffix='.part', dir=folder)
        os.close(fd)   # reopened per attempt; never left open, so Windows can delete it on failure
        try:
            got = 0; attempt = 0; last_error = None
            while True:
                try:
                    got = self._fetch(url, tmp, got, expected, name, progress)
                except HubError:
                    raise
                except (OSError, urllib.error.URLError, http.client.HTTPException) as e:   # dropped mid-transfer
                    last_error = e
                else:
                    if expected is None or got == expected:
                        break
                    last_error = f'connection closed at {got} of {expected} bytes'
                attempt += 1
                if attempt >= self.download_attempts:
                    raise HubError(f'{name}: download incomplete after {attempt} attempts ({last_error}); '
                                   f'got {got} of {expected or "?"} bytes. The connection or proxy keeps dropping large transfers.')
                if progress:
                    progress(f'{name} (resuming, attempt {attempt + 1})', got, expected)
                time.sleep(min(30, self.backoff * (2 ** attempt)))
            if expected and got != expected:
                raise HubError(f'{name}: size mismatch (expected {expected}, got {got})')
            with zipfile.ZipFile(tmp) as z:
                if 'meta.json' not in z.namelist():
                    raise HubError(f'{name}: not a VaM package (no meta.json)')
            final = folder / name
            os.replace(tmp, final)
            return final
        finally:
            try:
                if os.path.exists(tmp):
                    os.remove(tmp)
            except OSError:
                pass   # removed by clean_partials on the next download

    def _fetch(self, url, tmp, offset, expected, name, progress):
        """One transfer attempt, resuming at offset with an HTTP Range request when possible.
        Returns the number of bytes now in tmp."""
        headers = {'Range': f'bytes={offset}-'} if offset else None
        with self._request(url, headers=headers) as resp:
            ctype = resp.headers.get('Content-Type', '')
            if 'text/html' in ctype:
                raise HubError(f'{name}: the Hub returned a web page instead of the package (login or consent required).')
            status = getattr(resp, 'status', 200)
            if offset and status != 206:
                offset = 0            # server ignored the range: start over
            got = offset
            with open(tmp, 'r+b' if offset else 'wb') as out:
                out.seek(offset); out.truncate()
                while True:
                    chunk = resp.read(1 << 20)
                    if not chunk:
                        break
                    got += len(chunk)
                    if got > MAX_PACKAGE_BYTES or (expected and got > expected):
                        raise HubError(f'{name}: download larger than announced ({got} bytes)')
                    out.write(chunk)
                    if progress:
                        progress(name, got, expected)
        return got


def clean_partials(folder, min_age_s=120):
    """Removes leftover tmp*.part files of earlier failed downloads (older than min_age_s)."""
    now = time.time()
    for f in pathlib.Path(folder).glob('tmp*.part'):
        try:
            if now - f.stat().st_mtime > min_age_s:
                f.unlink()
        except OSError:
            pass


NOT_ON_HUB = 'not-on-hub.json'
UNAVAILABLE_TTL = 7 * 24 * 3600


def load_unavailable(path):
    """Packages the Hub said it does not have, with the time of that answer (skipped for 7 days)."""
    try:
        data = json.loads(pathlib.Path(path).read_text()) if path and pathlib.Path(path).is_file() else {}
    except (OSError, ValueError):
        return {}
    now = time.time()
    return {k: t for k, t in data.items() if isinstance(t, (int, float)) and now - t < UNAVAILABLE_TTL}


def save_unavailable(path, data):
    if not path:
        return
    try:
        pathlib.Path(path).parent.mkdir(parents=True, exist_ok=True)
        pathlib.Path(path).write_text(json.dumps(data, indent=1, sort_keys=True))
    except OSError:
        pass


def package_dependencies(var_path):
    with zipfile.ZipFile(var_path) as z:
        if 'meta.json' not in z.namelist():
            return []
        meta = json.loads(z.read('meta.json').decode('utf-8-sig'))
    deps = set()

    def walk(d):
        if isinstance(d, dict):
            for k, v in d.items():
                deps.add(k)
                if isinstance(v, dict):
                    walk(v.get('dependencies', {}))
    walk(meta.get('dependencies', {}))
    return sorted(deps)


def ensure_dependencies(var_path, fs, client, progress=None, max_packages=200):
    """Resolve every (recursive) dependency of var_path against the VaM folder; download missing ones.
    fs: VaMFileSystem for the VaM folder (updated as packages arrive). Returns a report dict."""
    report = {'installed': [], 'downloaded': [], 'missing': [], 'errors': []}
    memo = (fs.root / 'AddonPackages' / SUBFOLDER / NOT_ON_HUB) if fs.root else None
    unavailable = load_unavailable(memo)
    queue = list(package_dependencies(var_path)); seen = set()
    target = (fs.root / 'AddonPackages' / SUBFOLDER) if fs.root else None
    while queue and len(seen) < max_packages:
        batch = [r for r in dict.fromkeys(queue) if r not in seen]; queue = []
        if not batch:
            break
        seen.update(batch)
        need = []
        for r in batch:
            try:
                c, p, v = parse_dependency(r)
            except HubError as e:
                report['errors'].append(str(e)); continue
            pkg = fs.find_package(c, p, v)
            if not pkg and v.isdigit():
                # Like VaM: an exact version that is not installed falls back to the newest installed one.
                newer = fs.find_package(c, p, 'latest')
                if newer:
                    pkg = newer
                    report.setdefault('substituted', []).append({'package': r, 'using': newer.path.name})
            if pkg:
                report['installed'].append(r); queue += package_dependencies(pkg.path)
            elif r in unavailable:
                report['missing'].append({'package': r, 'reason': 'not available on the VaM Hub (checked earlier; '
                                          'rechecked after 7 days): get it from the creator'})
            else:
                need.append(r)
        if not need:
            continue
        if target is None:
            report['missing'] += need; continue
        try:
            found = client.find_packages(need)
        except Exception as e:
            report['errors'].append(f'Hub lookup failed: {e}'); report['missing'] += need; continue
        for r in need:
            info = found.get(r)
            if not info:
                report['missing'].append({'package': r, 'reason': 'not available on the VaM Hub (paid, Patreon-only or removed): get it from the creator'})
                unavailable[r] = time.time(); save_unavailable(memo, unavailable)
                continue
            try:
                if progress:
                    progress(f'Downloading {info["filename"]}', None)
                path = client.download(info, target, progress=(lambda n, g, t: progress(f'Downloading {n}: {g / 1e6:.1f} MB', (g / t) if t else None)) if progress else None)
                fs.add_package(path)
                report['downloaded'].append({'package': r, 'file': path.name, 'license': info.get('licenseType'), 'creator': info.get('username')})
                queue += package_dependencies(path)
            except Exception as e:
                report['missing'].append({'package': r, 'reason': str(e)})
    return report
