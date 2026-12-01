"""Build the pinned MinaCalc libraries. Requires Python 3 and a C++20 compiler."""
import argparse
import os
from pathlib import Path
import shlex
import shutil
import subprocess

root = Path(__file__).resolve().parent
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--target', choices=['linux-x64', 'win-x64'], default='win-x64' if os.name == 'nt' else 'linux-x64')
parser.add_argument('--cxx', default=os.environ.get('CXX', 'g++'), help='Compiler command, optionally with target arguments')
args = parser.parse_args()
compiler = shlex.split(args.cxx, posix=os.name != 'nt')
vendor = root / 'vendor' / 'minacalc'
out = vendor / 'native' / args.target
out.mkdir(parents=True, exist_ok=True)
for version in ['0.72.3', '0.73.0', '0.75.0']:
    stage = root / 'build-tools' / 'minacalc' / args.target / version
    if stage.exists(): shutil.rmtree(stage)
    shutil.copytree(vendor / version, stage)
    if version == '0.72.3':
        # Backport the later standalone build separation: remove only XML parameter I/O.
        # The calculator's formulas and default parameter values are left unchanged.
        ulbu = stage / 'MinaCalc' / 'Ulbu.h'
        text = ulbu.read_text()
        text = '\n'.join(line for line in text.splitlines() if not any(token in line for token in ['#include "../FileTypes/', '#include "RageUtil/']))
        start = text.index('\t[[nodiscard]] static auto make_mod_param_node(')
        text = text[:start] + '\n\tvoid load_calc_params_from_disk(bool = false) const {}\n\tvoid write_params_to_disk() const {}\n};\n'
        ulbu.write_text(text)
        cpp = stage / 'MinaCalc' / 'MinaCalc.cpp'
        cpp.write_text(cpp.read_text().replace('!DoesFileExist(calc_params_xml)', 'false'))
    cpp = stage / 'MinaCalc' / 'MinaCalc.cpp'
    # Upstream's standalone builds omit XML methods; omit the corresponding runtime-only call too.
    cpp.write_text(cpp.read_text().replace('ulbu_in_charge->load_calc_params_from_disk(true);', '(void)0;'))
    filename = f'jato_msd_{version}.dll' if args.target == 'win-x64' else f'libjato_msd_{version}.so'
    command = compiler + ['-std=c++20', '-O2', '-g0', '-s', '-DNDEBUG', '-DSTANDALONE_CALC', '-shared',
                          '-include', str(vendor / 'prelude.h'), '-I', str(stage / 'MinaCalc'),
                          str(stage / 'MinaCalc' / 'MinaCalc.cpp'), str(vendor / 'bridge.cpp'), '-o', str(out / filename)]
    if args.target == 'linux-x64': command += ['-fPIC', '-Wl,-Bsymbolic']
    if args.target == 'win-x64' and not any('zig' in part for part in compiler): command += ['-static-libgcc', '-static-libstdc++', '-static']
    subprocess.run(command, check=True)
    # Import libraries/debug symbols are build intermediates, not runtime assets.
    for extra in out.iterdir():
        if extra.suffix.lower() in {'.lib', '.pdb'}: extra.unlink()
    print(f'Built {filename}', flush=True)
