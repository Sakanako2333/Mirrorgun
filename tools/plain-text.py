#!/usr/bin/env python3
"""Writes a guide in Markdown as ordinary text for Notepad: plain-text.py <guide.md> <guide.txt>

Knows what the guides of this project use: headings, lists, tables, bold, code and links. Stops when a mark is left over.
"""
import re, sys, unicodedata

def words(text):
    text = re.sub(r'\[([^\]]+)\]\((https?://[^)]+)\)', r'\1 (\2)', text)
    text = re.sub(r'\[([^\]]+)\]\([^)]+\)', r'\1', text)
    text = re.sub(r'\*\*(.+?)\*\*', r'\1', text)
    return re.sub(r'`([^`]+)`', r'\1', text)

def width(text): return sum(2 if unicodedata.east_asian_width(c) in 'WF' else 1 for c in text)

def table(rows):
    """One column after the other: two texts side by side do not survive a narrow window."""
    head, *body = rows
    out = []
    for i, title in enumerate(head):
        out += [title + ('：' if any(ord(c) > 0x2E80 for c in title) else ':')] + ['  - ' + r[i] for r in body if i < len(r) and r[i]] + ['']
    return out[:-1]

def convert(source):
    out, rows = [], []
    for line in source.replace('\r\n', '\n').split('\n') + ['']:
        if line.startswith('|'):
            cells = [words(c.strip()) for c in line.strip().strip('|').split('|')]
            if not all(re.fullmatch(r':?-+:?', c) for c in cells): rows.append(cells)
            continue
        if rows: out += table(rows); rows = []
        if m := re.match(r'(#+) (.*)', line):
            title = words(m[2])
            if len(m[1]) == 1: out += [title, '=' * width(title)]
            else:
                while out and not out[-1]: out.pop()
                out += ['', '', title, '-' * width(title)]
        else: out.append(words(line))
    text = re.sub(r'\n{4,}', '\n\n\n', '\n'.join(out)).strip() + '\n'
    left = [l for l in text.split('\n') if re.search(r'\*\*|`|^#+ |^\||\]\(', l)]
    if left: sys.exit('Marks left over:\n' + '\n'.join(left))
    return text

if __name__ == '__main__':
    text = convert(open(sys.argv[1], encoding='utf-8').read())
    open(sys.argv[2], 'w', encoding='utf-8-sig', newline='\r\n').write(text)
