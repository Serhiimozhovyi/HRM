#!/usr/bin/env python3
"""Збирає design/ui-v4/index.html з src/ — один файл, без мережі."""
from pathlib import Path
src = Path(__file__).parent / 'src'
css = (src / 'base.css').read_text() + '\n' + (src / 'v3.css').read_text()
js = '\n'.join((src / f).read_text() for f in ['data.js', 'core.js', 'gen.js', 'cand.js', 'recruit.js', 'people.js', 'care.js', 'more.js', 'main.js'])
html = f"""<!DOCTYPE html>
<html lang="uk">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>AgriChain HRM — прототип UI v4</title>
<!-- Прототип UI v4. Усі дані вигадані. Збирається з src/ скриптом build.py — правте src/, а не цей файл. -->
<style>
{css}
</style>
</head>
<body>
{(src / 'icons.svg').read_text()}
{(src / 'shell.html').read_text()}
<script>
{js}
</script>
</body>
</html>
"""
(Path(__file__).parent / 'index.html').write_text(html)
print('index.html', len(html.encode()) // 1024, 'KB')
