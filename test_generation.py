"""Headless regression tests; run python -m unittest -v test_generation."""
import ast
import json
import math
import pathlib
import shutil
import struct
import subprocess
import tempfile
import types
import unittest
import wave
from unittest.mock import patch

# Exercise production backend without installing GUI packages or opening Tk.
tree = ast.parse(pathlib.Path(__file__).with_name('jatotrainer.py').read_text())
tree.body = [n for n in tree.body if not isinstance(n, ast.ClassDef)
             and not (isinstance(n, ast.Import) and any(a.name == 'customtkinter' for a in n.names))
             and not (isinstance(n, ast.FunctionDef) and n.name in ('gradient_heading', 'load_poppins'))
             and not (isinstance(n, ast.If) and '__name__' in ast.unparse(n.test))]
m = types.ModuleType('backend')
exec(compile(tree, 'jatotrainer.py', 'exec'), m.__dict__)

MAP = '''osu file format v14
[General]
AudioFilename: audio.wav
Mode: 3
PreviewTime: 2000
AudioLeadIn: 1000
[Metadata]
Artist:A
Title:T
Creator:C
Version:Hard
BeatmapID:42
Tags:test
[Difficulty]
CircleSize:4
OverallDifficulty:8
[Editor]
Bookmarks:1000,2000
[Events]
2,1000,2000
Sprite,Foreground,Centre,"image,1.png",320,240
 F,0,1000,2000,0,1
 L,2000,3
  M,0,100,200,320,240,400,240
 T,HitSound,1000,3000,1
  F,0,0,100,0,1
Animation,Foreground,Centre,"frame.png",320,240,4,100,LoopForever
Sample,1500,0,"sample.wav",80
[TimingPoints]
1000,500,4,2,0,100,1,0
2000,-50,4,2,0,100,0,0
[HitObjects]
64,192,1000,1,0,0:0:0:0:
192,192,2000,128,0,3000:0:0:0:0:
'''

class GenerationTests(unittest.TestCase):
    def test_hp_override_changes_output_and_checks_bounds(self):
        with tempfile.TemporaryDirectory() as folder:
            path = pathlib.Path(folder)/'test.osu'; path.write_text(MAP)
            header, sections = m.parse_osu(path)
            text, *_ = m.build_rate(header, sections, 1.3, '{diff} x{rate}', False, hp_override=6.5)
            self.assertIn('HPDrainRate:6.5', text)
            for hp in (-1, 11, float('nan')):
                with self.assertRaises(ValueError):
                    m.build_rate(header, sections, 1.3, '{diff}', False, hp_override=hp)

    def test_fixed_od_overrides_scaling_and_preserves_source(self):
        path = pathlib.Path(tempfile.gettempdir()) / 'jato-od-test.osu'
        path.write_text(MAP)
        try:
            header, sections = m.parse_osu(str(path))
            text, version, _, _ = m.build_rate(header, sections, 1.3, "{diff} OD{od}", True, od_override=7.5)
            self.assertIn("OverallDifficulty:7.5", text.replace("OverallDifficulty: ", "OverallDifficulty:"))
            self.assertIn("OD7.5", version)
            self.assertEqual(m.kv(m.sec(sections, 'Difficulty'), 'OverallDifficulty'), '8')
            for invalid in (-1, 11, float('nan'), float('inf')):
                with self.assertRaises(ValueError):
                    m.build_rate(header, sections, 1.3, '{diff}', False, od_override=invalid)
        finally:
            path.unlink()

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = pathlib.Path(self.temp.name)
        self.cache_patch = patch.object(m, 'AUDIO_CACHE_PATH', str(self.root/'user_audio_cache.json'))
        self.cache_patch.start()
        self.path = self.root/'original.osu'
        self.path.write_text(MAP)
        (self.root/'audio.wav').write_bytes(b'original audio')
        self.info = dict(path=str(self.path), artist='A', title='T', creator='C')
    def tearDown(self):
        self.cache_patch.stop()
        self.temp.cleanup()
    def generate(self, rates=(1.25,), pitch=False, fmt='{diff} ({rate}x)', ff='fake'):
        return list(m.generate(self.info, rates, fmt, pitch, False, lambda s: None, ff))
    @staticmethod
    def fake_audio(ff, src, dst, rate, pitch, bitrate=m.DEFAULT_BITRATE):
        pathlib.Path(dst).write_bytes(f'{rate}:{pitch}:{bitrate}'.encode())
    def maps(self):
        return sorted(p for p in self.root.glob('*.osu') if p != self.path)
    def test_new_audio_uses_central_cache_without_sidecars(self):
        with patch.object(m, 'make_audio', self.fake_audio):
            self.generate()
            self.assertFalse(list(self.root.glob('*.mp3.json')))
            audio=next(self.root.glob('*.mp3'))
            records=json.loads(pathlib.Path(m.AUDIO_CACHE_PATH).read_text())
            self.assertEqual(records[m._audio_cache_key(audio)]['sha256'],m._file_digest(audio))
        with patch.object(m, 'make_audio', side_effect=AssertionError('must reuse')):
            self.generate()
    def test_bitrate_defaults_to_192_and_is_part_of_cache_identity(self):
        calls=[]
        with patch.object(m, 'make_audio', lambda *a, **k: (calls.append(k['bitrate']), self.fake_audio(*a, **k))):
            self.generate()
            list(m.generate(self.info, (1.25,), '{diff} ({rate}x)', False, False, lambda s: None, 'fake', bitrate=320))
        self.assertEqual(calls, [192, 320])
        self.assertEqual(len(list(self.root.glob('*.mp3'))), 2)
    def test_rates_encode_in_parallel_and_publish_in_order(self):
        import threading
        barrier=threading.Barrier(3, timeout=10)  # deadlocks (BrokenBarrierError) if encodes run one at a time
        def fake(*a, **k):
            barrier.wait(); self.fake_audio(*a, **k)
        outputs=[]
        with patch.object(m, 'make_audio', fake):
            done=list(m.generate(self.info, (1.3, 1.1, 1.2), '{diff} ({rate}x)', False, False, lambda s: None, 'fake', result=outputs.append))
        self.assertEqual(done, [1.3, 1.1, 1.2])
        self.assertEqual([o['rate'] for o in outputs], [1.3, 1.1, 1.2])
        self.assertFalse(list(self.root.glob('.mmr-*')))
    def test_failed_rate_cleans_up_other_running_encodes(self):
        import time
        def fake(ff, src, dst, rate, pitch, bitrate=192):
            pathlib.Path(dst).write_bytes(b'partial')
            if rate == 1.1: raise RuntimeError('conversion failed')
            time.sleep(0.3)
        with patch.object(m, 'make_audio', fake), self.assertRaises(RuntimeError):
            list(m.generate(self.info, (1.1, 1.2, 1.3), '{diff} ({rate}x)', False, False, lambda s: None, 'fake'))
        self.assertFalse(self.maps())
        self.assertFalse(list(self.root.glob('.mmr-*')))
        self.assertFalse(list(self.root.glob('*.mp3')))
    def test_sidecar_migration_preserves_audio_and_reuses_it(self):
        with patch.object(m, 'make_audio', self.fake_audio): self.generate()
        audio=next(self.root.glob('*.mp3')); original=audio.read_bytes()
        cache=pathlib.Path(m.AUDIO_CACHE_PATH)
        record=json.loads(cache.read_text())[m._audio_cache_key(audio)]
        cache.unlink()
        sidecar=pathlib.Path(str(audio)+'.json'); sidecar.write_text(json.dumps(record))
        unknown=self.root/'unrelated.mp3.json';unknown.write_text('{"personal":true}')
        with patch.object(m, 'make_audio', side_effect=AssertionError('must reuse migrated audio')):
            self.generate()
        self.assertFalse(sidecar.exists())
        self.assertTrue(unknown.exists())
        self.assertEqual(audio.read_bytes(),original)
        self.assertEqual(len(self.maps()),1)
        self.assertEqual(json.loads(cache.read_text())[m._audio_cache_key(audio)],record)
    def test_failed_migration_keeps_sidecar(self):
        audio=self.root/'audio x1.25 mmr.mp3';audio.write_bytes(b'valid audio')
        record={'identity':'mmr-audio-v3-cbr320:test:1.25:False','sha256':m._file_digest(audio)}
        sidecar=pathlib.Path(str(audio)+'.json');sidecar.write_text(json.dumps(record))
        with patch.object(m, '_save_audio_records', side_effect=OSError('cannot save cache')):
            with self.assertRaises(OSError): self.generate()
        self.assertTrue(sidecar.exists())
        self.assertFalse(self.maps())
    def test_central_cache_preserves_records_from_other_folders(self):
        other={'identity':'mmr-audio-v3-cbr320:other','sha256':'unused'}
        m._save_audio_records({'other-folder.mp3':other})
        with patch.object(m, 'make_audio', self.fake_audio): self.generate()
        records=m._load_audio_cache()
        self.assertEqual(records['other-folder.mp3'],other)
        self.assertEqual(len(records),2)
    def test_preferred_filenames_and_pitch_collision_reuse(self):
        self.path.write_text(MAP.replace('Version:Hard', 'Version:< Obstinacy >'))
        self.info.update(artist='Fellowship', title='Hold Up Your Hearts (Again)', creator='Jhown')
        with patch.object(m, 'make_audio', self.fake_audio):
            self.generate((1.3,), pitch=True, fmt='{diff} x{rate}')
            expected='Fellowship - Hold Up Your Hearts (Again) (Jhown) [ Obstinacy  x1.3] [mmr-x1.3].osu'
            self.assertEqual(self.maps()[0].name, expected)
            audio=self.root/'audio x1.3 mmr.mp3'
            self.assertTrue(audio.exists())
            self.assertIn('AudioFilename: audio x1.3 mmr.mp3', self.maps()[0].read_text())
            self.generate((1.3,), pitch=False, fmt='{diff} x{rate}')
            self.assertTrue((self.root/'audio x1.3 mmr (2).mp3').exists())
            self.generate((1.3,), pitch=False, fmt='{diff} x{rate}')
            self.generate((1.3,), pitch=True, fmt='{diff} x{rate}')
            self.assertEqual(len(self.maps()), 2)
            self.assertEqual(len(list(self.root.glob('*.mp3'))), 2)
    def test_same_metadata_different_source_maps_are_preserved(self):
        with patch.object(m, 'make_audio', self.fake_audio):
            self.generate(fmt='{diff}')
            first=self.maps()[0]; data=first.read_bytes()
            other=self.root/'another source.osu'
            other.write_text(MAP.replace('64,192,1000,1', '64,192,1100,1'))
            self.info['path']=str(other)
            self.generate(fmt='{diff}')
            self.assertEqual(first.read_bytes(), data)
            outputs=[p for p in self.maps() if p!=other]
            self.assertEqual(len(outputs), 2)
    def test_timestamps_and_original_preserved(self):
        h, s = m.parse_osu(self.path)
        out, *_ = m.build_rate(h, s, 2, '{diff}', False)
        for value in ['PreviewTime: 1000', 'AudioLeadIn:500', 'Bookmarks:500,1000',
                      '500,250,4', '1000,-50,4', '64,192,500,1',
                      '192,192,1000,128,0,1500:', '2,500,1000',
                      ' F,0,500,1000,0,1', ' L,1000,3',
                      '  M,0,50,100,320,240,400,240', ' T,HitSound,500,1500,1',
                      '4,50,LoopForever', 'Sample,750,0,"sample.wav",80']:
            self.assertIn(value, out)
        self.assertEqual(self.path.read_text(), MAP)
    def test_close_rates_and_constant_names(self):
        with patch.object(m, 'make_audio', self.fake_audio):
            self.generate((1.2501, 1.2502), fmt='{diff}')
        self.assertEqual(len(self.maps()), 2)
        self.assertEqual(len(list(self.root.glob('*.mp3'))), 2)
        self.assertNotEqual(m.fmt_rate(1.2501), m.fmt_rate(1.2502))
    def test_pitch_modes_repeat_and_source_changes(self):
        with patch.object(m, 'make_audio', self.fake_audio) as _:
            self.generate(); original_output=self.maps()[0]; first=original_output.read_bytes()
            self.generate(); self.assertEqual(len(self.maps()), 1)
            self.generate(pitch=True); self.assertEqual(len(self.maps()), 2)
            (self.root/'audio.wav').write_bytes(b'changed source')
            self.generate(); self.assertEqual(len(self.maps()), 3)
            self.assertEqual(original_output.read_bytes(), first)
        self.assertEqual(len(list(self.root.glob('*.mp3'))), 3)
    def test_existing_output_is_preserved(self):
        with patch.object(m, 'make_audio', self.fake_audio):
            self.generate()
            old=self.maps()[0]; old.write_text('user edit')
            self.generate()
        self.assertEqual(old.read_text(), 'user edit')
        self.assertEqual(len(self.maps()), 2)
    def test_audio_failure_leaves_no_map_or_temporary(self):
        def fail(*args, **kwargs):
            pathlib.Path(args[2]).write_bytes(b'partial')
            raise RuntimeError('conversion failed')
        with patch.object(m, 'make_audio', fail), self.assertRaises(RuntimeError):
            self.generate()
        self.assertFalse(self.maps())
        self.assertFalse(list(self.root.glob('.mmr-*')))
    def test_missing_audio_and_ffmpeg(self):
        with self.assertRaises(RuntimeError): self.generate(ff=None)
        (self.root/'audio.wav').unlink()
        with self.assertRaises(FileNotFoundError): self.generate()
        self.assertFalse(self.maps())
    def test_corrupted_audio_is_not_reused_or_overwritten(self):
        with patch.object(m, 'make_audio', self.fake_audio):
            self.generate()
            audio=next(self.root.glob('*.mp3')); audio.write_bytes(b'user edit')
            self.generate()
        self.assertEqual(audio.read_bytes(), b'user edit')
        self.assertEqual(len(self.maps()), 2)
    def test_unsupported_storyboards_fail_before_writing(self):
        (self.root/'shared.osb').write_text('[Events]\n F,0,100,200,0,1')
        with self.assertRaisesRegex(ValueError, 'External'): self.generate()
        (self.root/'shared.osb').unlink()
        self.path.write_text(MAP.replace('2,1000,2000', 'Video,0,"video.mp4"'))
        with self.assertRaisesRegex(ValueError, 'Video'): self.generate()
        self.assertFalse(self.maps())
    def test_invalid_rates(self):
        for rate in [0, 1, 6, float('nan'), float('inf')]:
            with self.assertRaises(ValueError): self.generate((rate,))
        self.assertFalse(self.maps())
    def test_header_reader_stops_early_but_handles_unusual_order(self):
        path = self.root / 'odd.osu'
        def chart(*lines):
            path.write_text('\n'.join(('osu file format v14',) + lines) + '\n')
            return m.read_header_info(str(path))
        # Metadata after TimingPoints: the reader must not stop at the first red line.
        info = chart('[General]', 'Mode: 3', '[TimingPoints]', '0,250,4,1,0,100,1,0',
                     '[Metadata]', 'Title:Late', 'Version:X', '[Difficulty]', 'CircleSize:7', '[HitObjects]')
        self.assertEqual((info['title'], info['keys'], info['bpm']), ('Late', 7, 240))
        self.assertIsNone(chart('[General]', 'Mode: 0', '[Metadata]', 'Title:Std'))
        # Inherited lines before the first red line are skipped for BPM, as before.
        info = chart('[General]', 'Mode: 3', '[Metadata]', 'Title:T', '[Difficulty]', 'CircleSize:4', '[TimingPoints]',
                     '0,-100,4,1,0,100,0,0', '10,500,4,1,0,100,1,0', '20,300,4,1,0,100,1,0')
        self.assertEqual(info['bpm'], 120)

    def test_cache_same_mtime_modified_metadata(self):
        songs=self.root/'Songs'; folder=songs/'set'; folder.mkdir(parents=True)
        path=folder/'map.osu'; path.write_text(MAP)
        cache=str(self.root/'cache.json')
        with patch.object(m, 'CACHE_PATH', cache):
            first,_=m.scan_songs(songs)
            st=path.stat(); path.write_text(MAP.replace('Title:T', 'Title:Changed'))
            m.os.utime(path, ns=(st.st_atime_ns, st.st_mtime_ns))
            second,_=m.scan_songs(songs)
        self.assertEqual(first[0]['title'], 'T')
        self.assertEqual(second[0]['title'], 'Changed')

    def test_ln_transform_at_original_rate_reuses_audio_and_skips_ffmpeg(self):
        outputs = []
        done = list(m.generate(
            self.info, (1.0,), '{diff} ({rate}x)', False, False, lambda s: None, None,
            result=outputs.append, ln_mode='ln_to_notes', ln_density='1/4',
        ))
        self.assertEqual(done, [1.0])
        self.assertEqual(len(outputs), 1)
        self.assertFalse(list(self.root.glob('*.mp3')))
        self.assertEqual(outputs[0]['version'], 'Hard (1x) [NoLN 1/4]')
        _, sections = m.parse_osu(outputs[0]['path'])
        self.assertEqual(m.kv(m.sec(sections, 'General'), 'AudioFilename'), 'audio.wav')
        hits = m.sec(sections, 'HitObjects')
        # Original tap at 1000 + LN 2000..3000 at 120 BPM in 1/4 -> 1 + 9 = 10 tap notes
        self.assertEqual(len(hits), 10)
        self.assertTrue(all((int(line.split(',')[3]) & 128) == 0 for line in hits))

    def test_ln_transform_with_rate_scaling_and_audio_cache_reuse(self):
        calls = []
        with patch.object(m, 'make_audio', lambda *a, **k: (calls.append(a[3]), self.fake_audio(*a, **k))):
            first = []
            list(m.generate(
                self.info, (1.25,), '{diff} ({rate}x)', False, False, lambda s: None, 'fake',
                result=first.append, ln_mode='notes_to_ln', ln_gap='1/4',
            ))
            second = []
            list(m.generate(
                self.info, (1.25,), '{diff} ({rate}x)', False, False, lambda s: None, 'fake',
                result=second.append, ln_mode='ln_to_notes', ln_density='head',
            ))
        self.assertEqual(calls, [1.25])  # second run reuses cached 1.25x audio
        _, sec_ln = m.parse_osu(first[0]['path'])
        hits_ln = m.sec(sec_ln, 'HitObjects')
        # Original tap at 1000 (col 0) becomes LN 1000..1500 unscaled -> 800..1200 at 1.25x
        self.assertIn('64,192,800,128,0,1200:', hits_ln[0])
        self.assertIn('192,192,1600,128,0,2400:', hits_ln[1])
        self.assertEqual(first[0]['version'], 'Hard (1.25x) [FullLN 1/4]')
        self.assertEqual(second[0]['version'], 'Hard (1.25x) [NoLN]')

    def test_ln_format_placeholder(self):
        h, s = m.parse_osu(self.path)
        text, ver, _, _ = m.build_rate(h, s, 1.0, '{diff} {ln} ({rate}x)', False, ln_mode='ln_to_notes', ln_density='1/4')
        self.assertEqual(ver, 'Hard NoLN 1/4 (1x)')
        self.assertIn('Version:Hard NoLN 1/4 (1x)', text)

    def test_long_diff_name_and_deep_folder_stay_under_windows_max_path(self):
        # Unit checks on fit_stem
        short_folder = self.root / 'set'
        self.assertEqual(m.fit_stem(short_folder, 'Artist - Title (C) [Hard]', ' [mmr-x1.25].osu'),
                         'Artist - Title (C) [Hard]')
        bracketed = m.fit_stem(short_folder, 'Artist - Title (C) [' + ('D' * 180) + ']', ' [mmr-x1.25].osu', max_stem=80)
        self.assertLessEqual(len(bracketed), 80)
        self.assertTrue(bracketed.endswith(']'))
        self.assertFalse(bracketed.endswith(' ]'))

        very_deep = self.root / ('a' * 90) / ('b' * 90)
        hashed = m.fit_stem(very_deep, 'Artist - Title (C) [Diff]', ' [mmr-x1.25].osu', fallback_prefix='chart')
        self.assertLessEqual(len(str(very_deep / (hashed + ' [mmr-x1.25].osu'))), 255)
        too_deep = self.root / ('x' * 240)
        with self.assertRaises(ValueError):
            m.fit_stem(too_deep, 'A', ' [mmr-x1.25].osu')

        # End-to-end generate() inside a deep folder with a 150-char diff name and 120-char audio name
        deep_folder = self.root / ('Long Artist - Long Beatmap Set Folder Name ' + ('X' * 75))
        deep_folder.mkdir(parents=True)
        long_audio_name = ('A' * 120) + '.wav'
        (deep_folder / long_audio_name).write_bytes(b'original audio')
        long_diff = 'D' * 150
        chart_path = deep_folder / 'source.osu'
        chart_path.write_text(
            MAP.replace('AudioFilename: audio.wav', f'AudioFilename: {long_audio_name}')
               .replace('Version:Hard', f'Version:{long_diff}')
        )
        info = dict(path=str(chart_path), artist='ArtistName', title='TitleName', creator='MapperName')
        outputs = []
        with patch.object(m, 'make_audio', self.fake_audio):
            list(m.generate(info, (1.1, 1.25), '{diff} ({rate}x)', False, False, lambda s: None, 'fake', result=outputs.append))
        self.assertEqual(len(outputs), 2)
        for out in outputs:
            self.assertLessEqual(len(out['path']), 255)
            self.assertLessEqual(len(out['audio']), 255)
            stem = pathlib.Path(out['path']).name.rsplit(' [mmr-x', 1)[0]
            if '[' in stem:
                self.assertTrue(stem.endswith(']'))
                self.assertFalse(stem.endswith(' ]'))
                self.assertFalse(stem.endswith('.]'))
            _, sections = m.parse_osu(out['path'])
            audio_ref = m.kv(m.sec(sections, 'General'), 'AudioFilename')
            self.assertEqual(pathlib.Path(out['audio']).name, audio_ref)
            self.assertTrue((deep_folder / audio_ref).is_file())

    @unittest.skipUnless(shutil.which('ffmpeg') and shutil.which('ffprobe'), 'FFmpeg or ffprobe unavailable')
    def test_real_audio_speed_and_pitch_at_both_sample_rates(self):
        # A 1 kHz sine should become 1.25 kHz in pitch mode and stay 1 kHz
        # in tempo mode, with duration divided by 1.25 in both cases.
        for sr in (44100, 48000):
            src=self.root/f'{sr}.wav'
            with wave.open(str(src), 'wb') as f:
                f.setnchannels(1); f.setsampwidth(2); f.setframerate(sr)
                f.writeframes(b''.join(struct.pack('<h', int(15000*math.sin(2*math.pi*1000*i/sr))) for i in range(sr*2)))
            for pitch in (True, False):
                dst=self.root/f'{sr}-{pitch}.mp3'
                m.make_audio(shutil.which('ffmpeg'), str(src), str(dst), 1.25, pitch)
                probe=json.loads(subprocess.check_output([
                    'ffprobe','-v','error','-select_streams','a:0','-show_packets',
                    '-show_entries','packet=size','-of','json',str(dst)]))
                # 320 kbps MPEG-1 Layer III at 44.1 kHz: padded/unpadded
                # frames differ by one byte, unlike the previous VBR output.
                sizes={int(p['size']) for p in probe['packets']}
                self.assertTrue(sizes <= {1044, 1045}, sizes)
                raw=subprocess.check_output(['ffmpeg','-loglevel','error','-i',str(dst),'-f','s16le','-ac','1','-ar','44100','-'])
                samples=struct.unpack('<'+'h'*(len(raw)//2), raw)
                duration=len(samples)/44100
                self.assertAlmostEqual(duration, 1.6, delta=.06)
                center=samples[22050:44100]
                crossings=sum(a<=0<b for a,b in zip(center,center[1:]))
                self.assertAlmostEqual(crossings*2, 1250 if pitch else 1000, delta=15)

if __name__ == '__main__': unittest.main()
