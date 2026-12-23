#!/usr/bin/env python3
"""Build tools.json for the updates branch. Only GitHub API requests need a token."""
import datetime
import json
import os
import re
import sys
import urllib.request

ENCODERS = {
    'nvenc': 'rigaya/NVEnc',
    'qsvenc': 'rigaya/QSVEnc',
    'vceenc': 'rigaya/VCEEnc',
    'vtenc': 'zyzsdy/VTEnc',
}
GYAN = 'GyanD/codexffmpeg'
RIEDL = 'https://ffmpeg.martin-riedl.de'


def fetch(url):
    print(f'Fetching {url}', file=sys.stderr)
    request = urllib.request.Request(url, headers={'User-Agent': 'NegativeEncoder/6.0 tool-library'})
    if url.startswith('https://api.github.com/') and os.environ.get('GITHUB_TOKEN'):
        request.add_unredirected_header('Authorization', 'Bearer ' + os.environ['GITHUB_TOKEN'])
    with urllib.request.urlopen(request, timeout=35) as response:
        return response.read().decode('utf-8-sig')


def checksum(text, name):
    matches = re.findall(rf'^([a-fA-F0-9]{{64}})[ \t]+\*?{re.escape(name)}[ \t]*\r?$', text, re.M)
    if len(matches) != 1:
        raise ValueError(f'Expected one SHA-256 for {name}, found {len(matches)}')
    return matches[0]


def github_url(repo, asset):
    url = asset['browser_download_url']
    if not url.startswith(f'https://github.com/{repo}/releases/download/') or not url.endswith('/' + asset['name']):
        raise ValueError(f'Unexpected {repo} download URL: {url}')
    return url


def github_build(repo, release, pattern):
    assets = release['assets']
    matches = [a for a in assets if re.fullmatch(pattern, a['name'], re.I)]
    if not matches:  # Some published releases do not have builds for every platform.
        return None
    if len(matches) != 1:
        raise ValueError(f'{repo}: {len(matches)} assets match {pattern}')
    asset = matches[0]
    name = asset['name']
    url = github_url(repo, asset)
    digest = asset.get('digest')
    if digest is None:
        sums = [a for a in assets if a['name'].lower().endswith('sha256sums.txt')]
        if len(sums) != 1:
            raise ValueError(f'{repo}: no unique SHA256SUMS.txt for {name}')
        sha256 = checksum(fetch(github_url(repo, sums[0])), name)
    elif re.fullmatch(r'sha256:[a-fA-F0-9]{64}', digest):
        sha256 = digest[7:]
    else:
        raise ValueError(f'{repo}: invalid digest for {name}: {digest}')
    return {'source': release['html_url'], 'assets': [{'url': url, 'fileName': name, 'sha256': sha256}]}


def encoder(tool, repo):
    # Keep GitHub's order, including prereleases. Never promote an older build.
    page = 1
    while True:
        releases = json.loads(fetch(f'https://api.github.com/repos/{repo}/releases?per_page=5&page={page}'))
        if not isinstance(releases, list):
            raise ValueError(f'{repo}: expected a list of releases')
        release = next((r for r in releases if not r['draft']), None)
        if release is not None:
            break
        if len(releases) < 5:
            return None
        page += 1
    patterns = {'osx-arm64': r'vtenc-.+-macos-arm64\.zip'} if tool == 'vtenc' else {
        'win-x64': rf'{tool}C_[0-9.]+_x64\.7z',
        'linux-x64': rf'{tool}c_[0-9.]+_amd64\.deb',
    }
    version = release['tag_name'].removeprefix('v')
    if not version or not isinstance(release['prerelease'], bool):
        raise ValueError(f'{repo}: invalid release metadata')
    return {
        'version': version,
        'prerelease': release['prerelease'],
        'platforms': {rid: github_build(repo, release, pattern) for rid, pattern in patterns.items()},
    }


def riedl_build(html, platform, version):
    paths = re.findall(rf'href="(/download/{platform}/[0-9]+_{re.escape(version)})/ffmpeg\.zip"', html)
    if not paths:
        return None
    if len(paths) != 1:
        raise ValueError(f'Ambiguous FFmpeg {version} builds for {platform}: {paths}')
    assets = []
    for name in ('ffmpeg.zip', 'ffprobe.zip'):
        path = f'{paths[0]}/{name}'
        if f'href="{path}"' not in html:
            raise ValueError(f'Missing matching {path}')
        url = RIEDL + path
        assets.append({'url': url, 'fileName': name, 'sha256': checksum(fetch(url + '.sha256'), name)})
    return {'source': RIEDL + '/', 'assets': assets}


def ffmpeg():
    upstream = fetch('https://ffmpeg.org/download.html')
    versions = re.findall(r'ffmpeg-(\d+\.\d+(?:\.\d+)?)\.tar\.xz', upstream)
    if not versions:
        raise ValueError('No stable releases found on the FFmpeg download page')
    version = max(versions, key=lambda v: tuple(map(int, v.split('.'))))
    release = json.loads(fetch(f'https://api.github.com/repos/{GYAN}/releases/latest'))
    if release['draft'] or release['prerelease']:
        raise ValueError(f'{GYAN}: expected a published stable release')
    # Third-party builds can lag the official release.
    windows = None
    if release['tag_name'] == version:
        windows = github_build(GYAN, release, rf'ffmpeg-{re.escape(version)}-full_build\.zip')
    platforms = {'win-x64': windows}
    html = fetch(RIEDL + '/')
    if not re.search(r'href="/download/[^"]+/[0-9]+_[0-9.]+/ffmpeg\.zip"', html):
        raise ValueError(f'No stable builds found on {RIEDL}')
    for system, directory in [('osx', 'macos'), ('linux', 'linux')]:
        for arch, cpu in [('arm64', 'arm64'), ('x64', 'amd64')]:
            platforms[f'{system}-{arch}'] = riedl_build(html, f'{directory}/{cpu}', version)
    return {'version': version, 'prerelease': False, 'platforms': platforms}


def generate():
    tools = {'ffmpeg': ffmpeg()}
    for tool, repo in ENCODERS.items():
        tools[tool] = encoder(tool, repo)
    now = datetime.datetime.now(datetime.timezone.utc).isoformat(timespec='seconds')
    return {'schemaVersion': 1, 'generatedAt': now, 'tools': tools}


if __name__ == '__main__':
    print(json.dumps(generate(), indent=2))
