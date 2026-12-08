import hashlib
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import reduce_dirt_collision as subject

class DirtCollisionTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = Path(self.tmp.name)
        self.path = self.root / 'DirtImpact.prefab'
        self.original = b'prefab\n' + subject.OLD + b'other\n' + subject.OLD + b'tail\n'
        self.path.write_bytes(self.original)
        self.meta = Path(str(self.path) + '.meta')
        self.meta.write_text('fileFormatVersion: 2\nguid: ' + 'a'*32 + '\n')
        self.hash_patch = patch.object(subject, 'EXPECTED', hashlib.sha256(self.original).hexdigest())
        self.hash_patch.start()
    def tearDown(self):
        self.hash_patch.stop()
        self.tmp.cleanup()
    def test_dry_run_and_apply_change_only_two_fields(self):
        meta = self.meta.read_bytes()
        subject.prepare(self.root)
        self.assertEqual(self.path.read_bytes(), self.original)
        subject.prepare(self.root, apply=True)
        self.assertEqual(self.path.read_bytes(), self.original.replace(subject.OLD, subject.NEW))
        self.assertEqual(self.meta.read_bytes(), meta)
    def test_unexpected_prefab_fails_without_change(self):
        self.path.write_bytes(self.original + b'unexpected')
        with self.assertRaises(ValueError):
            subject.prepare(self.root, apply=True)
        self.assertEqual(self.path.read_bytes(), self.original + b'unexpected')
    def test_duplicate_fails(self):
        other = self.root / 'other'
        other.mkdir()
        (other / 'DirtImpact.prefab').write_bytes(self.original)
        with self.assertRaises(ValueError):
            subject.prepare(self.root, apply=True)

if __name__ == '__main__':
    unittest.main()
