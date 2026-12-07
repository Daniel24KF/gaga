import io
import struct
import unittest
from check_apk_alignment import elf_load_segments


def elf64(align=16384, offset=0, addr=0):
    ident = b'\x7fELF' + bytes([2, 1, 1]) + bytes(9)
    head = struct.pack('<HHIQQQIHHHHHH', 3, 183, 1, 0, 64, 0, 0, 64, 56, 1, 0, 0, 0)
    segment = struct.pack('<IIQQQQQQ', 1, 5, offset, addr, 0, 4096, 4096, align)
    return io.BytesIO(ident + head + segment)


class ElfTests(unittest.TestCase):
    def test_elf64_segment(self):
        self.assertEqual(elf_load_segments(elf64()), [(0, 0, 16384)])

    def test_elf32_segment(self):
        ident = b'\x7fELF' + bytes([1, 1, 1]) + bytes(9)
        header = struct.pack('<HHIIIIIHHHHHH', 3, 40, 1, 0, 52, 0, 0, 52, 32, 1, 0, 0, 0)
        segment = struct.pack('<IIIIIIII', 1, 0, 0, 0, 100, 100, 5, 16384)
        self.assertEqual(elf_load_segments(io.BytesIO(ident + header + segment)), [(0, 0, 16384)])

    def test_invalid(self):
        with self.assertRaises(ValueError):
            elf_load_segments(io.BytesIO(b'not ELF'))


if __name__ == '__main__':
    unittest.main()
