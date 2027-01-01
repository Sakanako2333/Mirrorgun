#!/usr/bin/env python3
"""Breaks the program on purpose, one small change at a time, and looks whether the tests notice.

  tools/mutate.py [--per 3] [--seed 1] [--jobs 4] [part ...]

A part is a project ("Paks") or a file ("Manager/OrderAdvisor.cs"). Works on copies of the last commit in a temporary folder,
never on this one. "missed" is a gap in the tests, unless the change makes no difference: that is for a person to judge."""
import argparse, os, queue, random, re, shutil, subprocess, sys, tempfile, threading, time
from concurrent.futures import ThreadPoolExecutor

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
# Projects that have no same-named *.Tests project are covered by these suites first.
SUITE_MAP = {
    'Contracts': ['Analysis', 'Deployment', 'Library', 'Manager'],
    'Ui': ['Dialogs', 'App'],
}
SWAPS = [(' == ', ' != '), (' != ', ' == '), (' && ', ' || '), (' || ', ' && '), (' < ', ' <= '), (' > ', ' >= '), (' <= ', ' < '), (' >= ', ' > '),
         ('.Any(', '.All('), ('.First(', '.Last('), (' + 1', ' + 2'), (' - 1', ' - 2'), ('OrderBy(', 'OrderByDescending(')]
WORDS = [('true', 'false'), ('false', 'true')]


def changes(path):
    for number, line in enumerate(open(path, encoding='utf-8-sig', newline='').read().split('\n')):
        text = line.strip()
        if not text or text.startswith(('//', 'using ', 'namespace ', '[')) or 'Tr("' in line or 'Trf($' in line or 'const ' in line or '=> throw' in line: continue
        for old, new in SWAPS:
            at = line.find(old)
            if at >= 0 and '"' not in line[:at]: yield number, line, line[:at] + new + line[at + len(old):]
        for old, new in WORDS:
            found = re.search(rf'\b{old}\b', line)
            if found and '"' not in line[:found.start()]: yield number, line, line[:found.start()] + new + line[found.end():]
        if re.match(r'^\s{8,}[A-Za-z_][\w.]*\(.*\);\r?$', line): yield number, line, re.match(r'\s*', line)[0] + ';'
        condition = re.match(r'^(\s*(?:else )?if \()(.+)\)(\r?)$', line)
        if condition and condition[2].count('(') == condition[2].count(')') and ' is not ' not in condition[2] and ' is { }' not in condition[2]:
            yield number, line, f'{condition[1]}!({condition[2]})){condition[3]}'


def main():
    ask = argparse.ArgumentParser(); ask.add_argument('--per', type=int, default=3); ask.add_argument('--seed', type=int, default=int(time.time()))
    ask.add_argument('--jobs', type=int, default=4); ask.add_argument('parts', nargs='*')
    ask = ask.parse_args()
    has_tests = set(d[8:-6] for d in os.listdir(f'{ROOT}/tests') if re.match(r'RonMods\.\w+\.Tests$', d) and os.path.isdir(f'{ROOT}/src/RonMods.{d[8:-6]}'))
    parts = [p.replace('\\', '/') for p in ask.parts] if ask.parts else sorted(d[8:] for d in os.listdir(f'{ROOT}/src') if d[8:] in has_tests or d[8:] in SUITE_MAP)
    for name in parts:
        project = name.split('/')[0]
        if project not in has_tests and project not in SUITE_MAP:
            sys.exit(f'No test suite maps to {project}.')
    print(f'seed {ask.seed}', flush=True)
    work = tempfile.mkdtemp(prefix='mirrorgun-mutate-')
    lanes = queue.Queue()
    for lane in range(ask.jobs):
        subprocess.run(['git', 'clone', '-q', ROOT, f'{work}/{lane}'], check=True); lanes.put(lane)
    env = dict(os.environ, PATH=os.path.expanduser('~/.dotnet') + os.pathsep + os.environ['PATH'], DOTNET_NOLOGO='1', DOTNET_CLI_TELEMETRY_OPTOUT='1', MSBUILDDISABLENODEREUSE='1')
    totals, missing_in_head, lock = {}, [], threading.Lock()

    def suite(lane, name):
        run = lambda *a, limit: subprocess.run(['dotnet', *a], cwd=f'{work}/{lane}', env=env, capture_output=True, text=True, errors='replace', timeout=limit)
        project = [f'tests/RonMods.{name}.Tests', '--artifacts-path', f'{work}/out{lane}']
        if run('build', *project, '-v', 'q', limit=600).returncode: return 'does not compile', ''
        try: done = run('run', '--no-build', '--project', *project, '--', '-stopOnFail', limit=300)
        except subprocess.TimeoutExpired: return 'undecided', 'took more than 5 minutes'
        failed = re.search(r'^\W*(?:\[\d+m)?\s*(.+?) \[FAIL\]', done.stdout, re.M)
        return ('passed' if done.returncode == 0 else 'caught'), failed[1].split('.Tests.')[-1][:90] if failed else ''

    def part(name):
        project = name.split('/')[0]
        files = [f'{ROOT}/src/RonMods.{name}'] if name.endswith('.cs') else [f'{d}/{f}' for d, _, fs in sorted(os.walk(f'{ROOT}/src/RonMods.{project}')) for f in sorted(fs)
            if f.endswith('.cs') and not re.search(r'[/\\](obj|bin|Demo)([/\\]|$)', d)]
        found = [(os.path.relpath(f, ROOT), *c) for f in files for c in changes(f)]
        # Of its own, so that the same seed breaks the same lines whichever part is first.
        random.Random(f'{ask.seed} {name}').shuffle(found)
        own = SUITE_MAP[project] if project in SUITE_MAP else [project]
        extras = [s for s in ('Manager', 'EndToEnd') if s not in own and project not in ('App', 'Dialogs', 'Ui')]
        chain = own + extras
        lane, done = lanes.get(), 0
        try:
            for file, number, old, new in found:
                if done == ask.per: break
                path = f'{work}/{lane}/{file}'
                if not os.path.exists(path):
                    with lock:
                        if file not in missing_in_head: missing_in_head.append(file)
                    continue
                source = open(path, encoding='utf-8', newline='').read(); lines = source.split('\n')
                if number >= len(lines) or lines[number].lstrip('\ufeff') != old: continue
                lines[number] = new
                open(path, 'w', encoding='utf-8', newline='').write('\n'.join(lines))
                try:
                    # Its own suite(s) first, then those that use it.
                    for by in chain:
                        result, test = suite(lane, by)
                        if result != 'passed': break
                finally: open(path, 'w', encoding='utf-8', newline='').write(source)
                if result == 'does not compile': continue
                done += 1; result = 'missed' if result == 'passed' else result
                with lock:
                    totals[result] = totals.get(result, 0) + 1
                    print(f'{result:9} {file}:{number + 1}  {old.strip()[:120]}  ->  {new.strip()[:120]}  {"by " + by + " " + test if result != "missed" else ""}', flush=True)
        finally: lanes.put(lane)

    try:
        with ThreadPoolExecutor(ask.jobs) as pool: list(pool.map(part, parts))
        if missing_in_head:
            print('skipped uncommitted file(s) not in HEAD: ' + ', '.join(sorted(missing_in_head)), file=sys.stderr)
        print(', '.join(f'{count} {result}' for result, count in sorted(totals.items())) or '0 mutations run')
        if sum(totals.values()) == 0: sys.exit(2)
    finally: shutil.rmtree(work, ignore_errors=True)


if __name__ == '__main__': sys.exit(main())
