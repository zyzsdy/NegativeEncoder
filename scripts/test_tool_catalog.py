import json
import unittest
from unittest.mock import patch

import generate_tool_catalog as catalog

HASH = 'a' * 64


def release(repo, tag, *names, prerelease=False):
    base = f'https://github.com/{repo}/releases'
    return {'draft': False, 'prerelease': prerelease, 'tag_name': tag, 'html_url': f'{base}/tag/{tag}',
            'assets': [{'name': name, 'browser_download_url': f'{base}/download/{tag}/{name}',
                        'digest': 'sha256:' + HASH} for name in names]}


class CatalogTests(unittest.TestCase):
    def test_latest_published_includes_prereleases_and_selects_platform_binaries(self):
        for tool in ('nvenc', 'qsvenc', 'vceenc'):
            with self.subTest(tool=tool):
                repo = catalog.ENCODERS[tool]
                name = repo.split('/')[1]
                windows = f'{name}C_9.41_x64.7z'
                linux = f'{tool}c_9.41_amd64.deb'
                newest = release(repo, '9.41', windows, linux, f'{name}C_9.41_Win32.7z',
                                 f'Aviutl_{name}_9.41.zip', prerelease=True)
                data = [{'draft': True}, newest, release(repo, '9.40')]
                with patch.object(catalog, 'fetch', return_value=json.dumps(data)):
                    entry = catalog.encoder(tool, repo)
                self.assertTrue(entry['prerelease'])
                self.assertEqual(entry['version'], '9.41')
                for rid, filename in [('win-x64', windows), ('linux-x64', linux)]:
                    build = entry['platforms'][rid]
                    self.assertEqual(build['source'], newest['html_url'])
                    self.assertEqual(build['assets'], [{
                        'fileName': filename, 'sha256': HASH,
                        'url': f'https://github.com/{repo}/releases/download/9.41/{filename}'}])

    def test_vtenc_checksum_file_requires_exact_entry(self):
        repo = catalog.ENCODERS['vtenc']
        name = 'vtenc-0.1.0-alpha.1-macos-arm64.zip'
        newest = release(repo, 'v0.1.0-alpha.1', name, 'vtenc-SHA256SUMS.txt', prerelease=True)
        newest['assets'][0]['digest'] = None
        data = json.dumps([newest])
        with patch.object(catalog, 'fetch', side_effect=[data, f'{HASH} *{name}\r\n']):
            entry = catalog.encoder('vtenc', repo)
        self.assertEqual(entry['version'], '0.1.0-alpha.1')
        self.assertEqual(entry['platforms']['osx-arm64']['assets'][0]['sha256'], HASH)
        with patch.object(catalog, 'fetch', side_effect=[data, f'{HASH}  {name}.other\n']):
            with self.assertRaisesRegex(ValueError, 'SHA-256'):
                catalog.encoder('vtenc', repo)

    def test_missing_build_never_uses_an_older_version(self):
        repo = catalog.ENCODERS['nvenc']
        data = [release(repo, '9.42'), release(repo, '9.41', 'NVEncC_9.41_x64.7z')]
        with patch.object(catalog, 'fetch', return_value=json.dumps(data)):
            self.assertIsNone(catalog.encoder('nvenc', repo)['platforms']['win-x64'])
        with patch.object(catalog, 'fetch', return_value='[{"draft":true}]'):
            self.assertIsNone(catalog.encoder('nvenc', repo))

    def test_ambiguous_assets_and_malformed_digests_stop_publication(self):
        repo = catalog.ENCODERS['nvenc']
        newest = release(repo, '9.41', 'NVEncC_9.41_x64.7z', 'NVEncC_9.42_x64.7z')
        with patch.object(catalog, 'fetch', return_value=json.dumps([newest])):
            with self.assertRaisesRegex(ValueError, '2 assets'):
                catalog.encoder('nvenc', repo)
        newest['assets'].pop()
        newest['assets'][0]['digest'] = 'sha256:bad'
        with patch.object(catalog, 'fetch', return_value=json.dumps([newest])):
            with self.assertRaisesRegex(ValueError, 'invalid digest'):
                catalog.encoder('nvenc', repo)

    def test_ffmpeg_matches_official_version_and_pairs_archives_by_build(self):
        windows = release(catalog.GYAN, '9.10', 'ffmpeg-9.10-full_build.zip', 'ffmpeg-9.10-essentials_build.zip')
        base = '/download/macos/arm64/1234_9.10/'
        urls = {
            'https://ffmpeg.org/download.html': 'ffmpeg-9.9.tar.xz ffmpeg-9.10.tar.xz',
            f'https://api.github.com/repos/{catalog.GYAN}/releases/latest': json.dumps(windows),
            catalog.RIEDL + '/': f'href="{base}ffmpeg.zip" href="{base}ffprobe.zip"',
            catalog.RIEDL + base + 'ffmpeg.zip.sha256': f'{HASH}  ffmpeg.zip\n',
            catalog.RIEDL + base + 'ffprobe.zip.sha256': f'{HASH}  ffprobe.zip\n',
        }
        with patch.object(catalog, 'fetch', side_effect=urls.__getitem__):
            builds = catalog.ffmpeg()['platforms']
            self.assertEqual(builds['win-x64']['assets'][0]['fileName'], 'ffmpeg-9.10-full_build.zip')
            self.assertEqual([a['fileName'] for a in builds['osx-arm64']['assets']], ['ffmpeg.zip', 'ffprobe.zip'])
            self.assertIsNone(builds['linux-arm64'])
            urls['https://ffmpeg.org/download.html'] = 'ffmpeg-10.0.tar.xz'
            self.assertTrue(all(build is None for build in catalog.ffmpeg()['platforms'].values()))

    def test_ffmpeg_rejects_draft_or_prerelease(self):
        for flag in ('draft', 'prerelease'):
            data = {**release(catalog.GYAN, '9.1'), flag: True}
            with patch.object(catalog, 'fetch', side_effect=['ffmpeg-9.1.tar.xz', json.dumps(data)]):
                with self.assertRaisesRegex(ValueError, 'stable release'):
                    catalog.ffmpeg()
