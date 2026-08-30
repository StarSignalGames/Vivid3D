import re
from pathlib import Path

src = Path(__file__).parent / "Story Ideas.txt"
dst = Path(__file__).parent / "Story Ideas (SFW).txt"

lines = src.read_text(encoding="utf-8").splitlines(keepends=True)
out: list[str] = []
i = 0

while i < len(lines):
    line = lines[i]
    stripped = line.strip()

    if stripped.startswith("If you want to know the names of my rapists"):
        out.append("[Personal notes omitted in SFW version.]\n")
        out.append("\n")
        i += 1
        while i < len(lines) and lines[i].strip() and not lines[i].strip().startswith('"'):
            i += 1
        continue

    replacements = [
        (
            "He'll kiss your ass until you die of de-hydration.",
            "He'll flatter you relentlessly until you die of dehydration.",
        ),
        ("murder injections/surgery", "unwanted medical procedures"),
        ("If he tries any crap like sectioning", "If he tries anything like sectioning"),
        ("How fucking special", "How very special"),
        (
            '"The Rape Of Anthony Robert Wells Must Stop." - Fuck someone else…',
            '"The Harassment Of Anthony Robert Wells Must Stop." - Leave someone else alone…',
        ),
        ('"Nigga, I am the game."', '"I am the game."'),
        (
            "The 'voices/doctors' using the network to get their horrid sex with any thing they like. Sometimes it's even humans.",
            "The 'voices/doctors' misusing the network to inflict psychological harm on whoever they choose — sometimes even on real people.",
        ),
        ('"SexBreak" - Comedy', '"Rest Break" - Comedy'),
        ('"Love & Sex" - What else is there?', '"Love & Life" - What else is there?'),
        ("It's gotta be a felling", "It's gotta be a feeling"),
    ]
    for old, new in replacements:
        line = line.replace(old, new)

    out.append(line)
    i += 1

text = "".join(out)
text = re.sub(r"\bfuck(?:ing|ed|s)?\b", "darn", text, flags=re.I)
text = re.sub(r"\bFuck\b", "Leave alone", text)
text = re.sub(r"\bbastards?\b", "people", text, flags=re.I)
text = re.sub(r"\bNigga\b", "", text, flags=re.I)
text = re.sub(r"\bkiss your ass\b", "flatter you relentlessly", text, flags=re.I)

dst.write_text(text, encoding="utf-8", newline="")
print(f"Wrote {len(out)} lines to {dst}")
