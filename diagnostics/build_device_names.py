"""Build a local device-label cache from the player's installed game/scenario files."""
import argparse
import csv
import re
from pathlib import Path


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--game-content", type=Path, required=True)
    parser.add_argument("--scenario", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    labels = {}
    blocks = set()
    for root in (args.game_content, args.scenario):
        config = root / "Configuration" / "BlocksConfig.ecf"
        if not config.exists():
            config = root / "Content" / "Configuration" / "BlocksConfig.ecf"
        if config.exists():
            content = config.read_text(encoding="utf-8-sig", errors="replace")
            blocks.update(re.findall(r"^\s*\{\s*Block\s+Id:\s*\d+\s*,\s*Name:\s*([^,\s}]+)", content, re.M))
            blocks.update(re.findall(r"^\s*\{\s*Block\s+Name:\s*([^,\s}]+)", content, re.M))
        localization = root / "Extras" / "Localization.csv"
        if localization.exists():
            with localization.open(encoding="utf-8-sig", newline="", errors="replace") as source:
                for row in csv.DictReader(source):
                    if row.get("KEY") and row.get("English"):
                        labels[row["KEY"]] = row["English"]
    args.output.parent.mkdir(parents=True, exist_ok=True)
    with args.output.open("w", encoding="utf-8", newline="") as target:
        for key in sorted(blocks):
            label = labels.get(key, "")
            if key and label and not any(c in label for c in "\t\r\n"):
                target.write(f"{key}\t{label}\n")


if __name__ == "__main__":
    main()
