#!/usr/bin/env python3
"""Extract one HLSLPROGRAM from ShaderLab for standalone syntax checking.

This does not implement Unity's shader preprocessing or prove mobile rendering works.
"""
import argparse
from pathlib import Path


def extract(source):
    lines = source.splitlines()
    starts = [i for i, line in enumerate(lines) if line.strip() == 'HLSLPROGRAM']
    ends = [i for i, line in enumerate(lines) if line.strip() == 'ENDHLSL']
    if len(starts) != 1 or len(ends) != 1 or starts[0] >= ends[0]:
        raise ValueError('expected one correctly ordered HLSLPROGRAM/ENDHLSL block')
    # Unity-specific pragmas select entry points; standalone glslang receives them via -e.
    code = [line for line in lines[starts[0] + 1:ends[0]] if not line.strip().startswith('#pragma ')]
    return '\n'.join(code) + '\n'


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('shader')
    parser.add_argument('output')
    args = parser.parse_args()
    source = Path(args.shader)
    destination = Path(args.output)
    if source.resolve() == destination.resolve():
        parser.error('output must differ from input')
    destination.write_text(extract(source.read_text(encoding='utf-8')), encoding='utf-8')


if __name__ == '__main__':
    main()
