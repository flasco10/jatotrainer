"""Headless unit tests for Pack and Marathon draft persistence."""
import pathlib
import tempfile
import unittest

import drafts


class DraftTests(unittest.TestCase):
    def test_draft_path_round_trip_overwrite_and_clear(self):
        with tempfile.TemporaryDirectory() as tmp:
            cfg = pathlib.Path(tmp) / 'config.json'
            path = drafts.draft_path(str(cfg), 'pack')
            self.assertEqual(pathlib.Path(path).parent, pathlib.Path(tmp))
            self.assertIsNone(drafts.load_draft(path))

            first = {'version': 1, 'name': 'Jump Pack', 'entries': [{'info': {'path': 'a.osu'}}]}
            drafts.save_draft(path, first)
            self.assertEqual(drafts.load_draft(path), first)

            second = {'version': 1, 'name': 'Jump Pack 2', 'entries': [{'info': {'path': 'a.osu'}}, {'info': {'path': 'b.osu'}}]}
            drafts.save_draft(path, second)
            self.assertEqual(drafts.load_draft(path), second)

            drafts.clear_draft(path)
            self.assertIsNone(drafts.load_draft(path))
            # Clearing an already-missing draft must not raise.
            drafts.clear_draft(path)

    def test_corrupted_or_invalid_draft_returns_none(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = pathlib.Path(tmp) / '.jatotrainer_marathon_draft.json'
            path.write_text('{not valid json', encoding='utf-8')
            self.assertIsNone(drafts.load_draft(str(path)))
            path.write_text('{"name": "missing entries"}', encoding='utf-8')
            self.assertIsNone(drafts.load_draft(str(path)))
            path.write_text('["list"]', encoding='utf-8')
            self.assertIsNone(drafts.load_draft(str(path)))

    def test_draft_summary_singular_plural_and_untitled(self):
        self.assertEqual(drafts.draft_summary({'name': 'Chord', 'entries': [1]}, 'charts'), 'Chord (1 chart)')
        self.assertEqual(drafts.draft_summary({'name': 'Chord', 'entries': [1, 2]}, 'charts'), 'Chord (2 charts)')
        self.assertEqual(drafts.draft_summary({'name': '', 'entries': []}, 'songs'), 'Untitled (0 songs)')


if __name__ == '__main__':
    unittest.main()
