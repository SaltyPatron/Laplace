#!/usr/bin/env python3
"""Inventory the installed Native recipe estate without loading data or a database.

Names, aliases, content locations, dependencies and decomposers belong to the
recipe/source declarations. Operational schedules and completion thresholds may
select these sources, but must resolve their names through this catalog.
"""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import re
import subprocess

ROOT = Path(__file__).resolve().parent.parent


def recipe_root() -> Path:
    explicit = os.environ.get("LAPLACE_RECIPES")
    prefix = Path(os.environ.get("LAPLACE_INSTALL_PREFIX", "/opt/laplace"))
    runtime = Path(os.environ.get("LAPLACE_INGEST_RUNTIME", str(prefix / "app" / "cli")))
    candidates = [Path(explicit)] if explicit else [
        runtime / "share" / "laplace" / "recipes",
        runtime / "native" / "recipe-engine" / "share" / "laplace" / "recipes",
        prefix / "share" / "laplace" / "recipes",
        Path(os.environ.get("LAPLACE_SRC", ROOT.parent)) / "Laplace-Engine" / "recipes",
    ]
    for candidate in candidates:
        if (candidate / "order").is_file():
            return candidate
    raise ValueError(f"Native recipe estate has no order declaration: {candidates}; declare LAPLACE_RECIPES")


def declarations(path: Path) -> dict[str, list[str]]:
    result: dict[str, list[str]] = {}
    for line in path.read_text(encoding="utf-8-sig").splitlines():
        line = re.split(r"(?:^|\s)#", line, maxsplit=1)[0].strip()
        if not line:
            continue
        key, _, value = line.partition(" ")
        if "\t" in key:
            key, value = line.split(None, 1)
        result.setdefault(key, []).append(value.strip())
    return result


def words(fields: dict[str, list[str]], key: str) -> list[str]:
    return [word for line in fields.get(key, []) for word in line.split()]


def recipe(path: Path, root: Path) -> dict:
    fields = declarations(path)
    grammar = fields.get("grammar", [""])[0]
    if "format" in fields:
        name = fields["format"][0]
        if not re.fullmatch(r"[a-zA-Z0-9_-]+", name):
            raise ValueError(f"Invalid format name: {name}")
        grammar = declarations(root / "formats" / f"{name}.format").get("grammar", [grammar])[0]
    return {"name": fields.get("name", [path.stem])[0],
            "grammar": grammar,
            "like": fields.get("like", [""])[0], "match": words(fields, "match")}


def load_catalog(root: Path | None = None) -> dict:
    root = root or recipe_root()
    sources = {}
    accepted = {}
    formats = [recipe(path, root) for path in sorted(root.glob("*.recipe"))]
    for path in sorted(root.glob("*/source")):
        fields = declarations(path)
        name = fields.get("name", [""])[0]
        if name != path.parent.name or not re.fullmatch(r"[a-z0-9][a-z0-9-]*", name):
            raise ValueError(f"Invalid source name: {path}")
        aliases = words(fields, "aliases")
        category = fields.get("category", [""])[0]
        if category and not re.fullmatch(r"[a-z0-9][a-z0-9-]*", category):
            raise ValueError(f"Invalid category slug '{category}' in {path}")
        foundation = "foundation" in fields
        opt_in = "opt-in" in fields
        if foundation and opt_in:
            raise ValueError(f"Source cannot be both foundation and opt-in: {path}")
        for key in [name, *aliases]:
            if not re.fullmatch(r"[a-z0-9][a-z0-9-]*", key) or key in accepted:
                raise ValueError(f"Invalid or duplicate source name or alias: {key}")
            accepted[key] = name
        entry = {
            "name": name, "aliases": aliases,
            "category": category,
            "foundation": foundation,
            "opt_in": opt_in,
            "witness": fields.get("witness", [""])[0],
            "lineage": fields.get("lineage", [""])[0],
            "held": fields.get("held", [""])[0],
            "roots": fields.get("root", []), "files": fields.get("files", []),
            "after": words(fields, "after"), "reads": words(fields, "reads"),
            "recipes": [recipe(p, root) for p in sorted(path.parent.glob("*.recipe"))],
        }
        if "zip" in fields:
            zip_parts = fields["zip"][0].split()
            if len(zip_parts) != 2:
                raise ValueError(f"Invalid zip declaration in {path}")
            entry["zip"] = {"archive": zip_parts[0], "members": zip_parts[1]}
        sources[name] = entry
    order = [line.split("#", 1)[0].strip() for line in (root / "order").read_text(encoding="utf-8-sig").splitlines()]
    order = [name for name in order if name]
    if not order or len(order) != len(set(order)) or set(order) - sources.keys():
        raise ValueError("recipes/order is empty, duplicated or names an undeclared source")
    earlier = set()
    for name in order:
        if set(sources[name]["after"]) - earlier:
            raise ValueError(f"Source '{name}' has dependencies missing or later in recipes/order")
        earlier.add(name)
    # The Engine also admits declared sources not yet selected by the default
    # campaign. Append them in dependency order instead of hiding them from CLI.
    while len(order) < len(sources):
        ready = [name for name, source in sources.items()
                 if name not in earlier and set(source["after"]) <= earlier]
        if not ready:
            raise ValueError("Sources have missing or cyclic dependencies")
        name = ready[0]
        order.append(name)
        earlier.add(name)
    all_recipes = {r["name"]: r for s in sources.values() for r in s["recipes"]}
    all_recipes.update({r["name"]: r for r in formats})

    def inherited(r: dict, active: set[str]) -> None:
        if not r["like"]:
            return
        parent = r["like"]
        if parent not in all_recipes or parent in active:
            raise ValueError(f"Missing or cyclic recipe inheritance: {r['name']} -> {parent}")
        inherited(all_recipes[parent], active | {parent})
        r["grammar"] = all_recipes[parent]["grammar"]
        r["like"] = ""

    for r in all_recipes.values():
        inherited(r, {r["name"]})
    return {"sources": [sources[name] for name in order], "formats": formats}


def canonical_source(name: str, catalog: dict | None = None) -> str:
    key = name.lower()
    for source in (catalog or load_catalog())["sources"]:
        if key == source["name"] or key in source["aliases"]:
            return source["name"]
    return key  # explicit managed/operator commands are resolved by their owner


def list_categories(catalog: dict, exclude_opt_in_only: bool = False) -> list[str]:
    seen: list[str] = []
    for source in catalog["sources"]:
        cat = source.get("category", "")
        if not cat or cat in seen:
            continue
        if exclude_opt_in_only and not any(
            not s.get("opt_in") for s in catalog["sources"] if s.get("category") == cat
        ):
            continue
        seen.append(cat)
    return seen


def category_sources(catalog: dict, slug: str, allow_opt_in: bool = False) -> list[str]:
    if slug == "foundation":
        return [s["name"] for s in catalog["sources"] if s.get("foundation") and not s.get("opt_in")]
    matched = [s for s in catalog["sources"] if s.get("category") == slug]
    if not matched:
        raise ValueError(f"Unknown corpus category: {slug}")
    selected = [s["name"] for s in matched if not s.get("opt_in") or allow_opt_in]
    if not selected:
        raise ValueError(
            f"Category '{slug}' contains only opt-in/local sources; name a source explicitly or pass --allow-opt-in"
        )
    return selected


def workflow_choices(catalog: dict, write: bool = False) -> None:
    """Materialize GitHub's static dropdowns from the canonical recipe inventory."""
    foundation_catalog = [s["name"] for s in catalog["sources"] if s.get("foundation") and not s.get("opt_in")]
    manifest = json.loads((ROOT / "scripts/win/witness-manifest.json").read_text(encoding="utf-8"))
    manifest_foundation = [canonical_source(name, catalog) for name in manifest["foundation"]["sources"]]
    if manifest_foundation != foundation_catalog:
        raise ValueError(
            "witness-manifest.json foundation.sources differs from recipe foundation declarations:\n"
            f"  manifest: {manifest_foundation}\n"
            f"  recipes:  {foundation_catalog}"
        )
    selections = [
        ("seed-foundation.yml", "source", ["ladder", *foundation_catalog]),
        ("seed-category.yml", "category", ["foundation", *list_categories(catalog, exclude_opt_in_only=True)]),
        ("seed-relations.yml", "source", [s["name"] for s in catalog["sources"] if not s.get("opt_in")]),
    ]
    for name, field, choices in selections:
        path = ROOT / ".github/workflows" / name
        content = path.read_text(encoding="utf-8")
        pattern = rf"(      {re.escape(field)}:\n.*?        options: )\[[^\n]*\]"
        rendered, count = re.subn(pattern, lambda m: m[1] + "[" + ", ".join(choices) + "]", content, count=1, flags=re.S)
        if count != 1:
            raise ValueError(f"{name}: {field} must be a catalog dropdown")
        if rendered != content:
            if not write:
                raise ValueError(f"{name}: corpus choices differ from the recipe catalog; run ingest_catalog.py --write-workflow-choices")
            path.write_text(rendered, encoding="utf-8")


def journal_source(name: str, catalog: dict | None = None) -> str:
    """Use the Native producer's canonical name; managed operators retain their owner mapping."""
    catalog = catalog or load_catalog()
    key = canonical_source(name, catalog)
    if any(source["name"] == key for source in catalog["sources"]):
        return key
    gates = json.loads((ROOT / "scripts/decomposer-gates.json").read_text(encoding="utf-8"))
    entry = gates["sources"].get(key)
    if not entry:
        raise ValueError(f"No journal source for {name!r}")
    return entry["decomposer"]


def markdown(catalog: dict) -> str:
    lines = ["## Ingestion catalog", "", "| Command | Source / witness | Content | Decomposers | After |",
             "|---|---|---|---|---|"]
    for s in catalog["sources"]:
        command = s["aliases"][0] if s["aliases"] else s["name"]
        names = ", ".join([s["name"], *s["aliases"]])
        formats = ", ".join(sorted({r["grammar"] or r["name"] for r in s["recipes"]} | set(s["reads"])))
        patterns = sorted({pattern for recipe in s["recipes"] for pattern in recipe["match"]})
        content = "; ".join(s["files"] or s["roots"]) or s["held"]
        if patterns:
            content += "; matches " + ", ".join(patterns)
        cells = [f"`{command}`", f"{names}; {s['witness']}", content, formats, ", ".join(s["after"])]
        lines.append("| " + " | ".join(c.replace("|", "&#124;") for c in cells) + " |")
    lines.extend(["", "## File decomposers", "", "| Format | Grammar | Matches |", "|---|---|---|"])
    for r in catalog["formats"]:
        lines.append(f"| {r['name']} | {r['grammar']} | {', '.join(r['match'])} |")
    return "\n".join(lines)


def grammar_sources(catalog: dict, recipes: Path, lock: Path) -> str:
    aliases = dict(line.split("\t") for line in
                   (recipes.parent / "grammar-sources.tsv").read_text().splitlines()[1:] if line)
    cmake = (ROOT / "engine/core/grammars/CMakeLists.txt").read_text()
    required = set(re.findall(r'\$\{_TSG\}/([^/"\s]+)', cmake))
    definitions = [*catalog["formats"], *(recipe for source in catalog["sources"] for recipe in source["recipes"])]
    for recipe in definitions:
        language = recipe["grammar"]
        if not language or language in {"text", "layout", "pgn"} or (recipes / "formats/grammars" / language).is_dir():
            continue
        required.add(aliases.get(language, "tree-sitter-" + language))
    rows = {}
    for line in lock.read_text().splitlines():
        if not line or line.startswith("#"):
            continue
        name, revision, origin = line.split("\t")
        if name in rows or not re.fullmatch(r"[0-9a-f]{40}", revision) or not origin.startswith("https://"):
            raise ValueError(f"Invalid locked grammar source: {line}")
        rows[name] = line
    missing = required - rows.keys()
    if missing:
        raise ValueError("No locked grammar revision for: " + ", ".join(sorted(missing)))
    return "\n".join(rows[name] for name in sorted(required))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--recipes", type=Path)
    parser.add_argument("--format", choices=("json", "markdown", "names"), default="json")
    parser.add_argument("--resolve")
    parser.add_argument("--journal-source")
    parser.add_argument("--list-categories", action="store_true")
    parser.add_argument("--category", help="List ordered source names in a canonical corpus category (or 'foundation')")
    parser.add_argument("--foundation", action="store_true", help="List ordered foundation source names")
    parser.add_argument("--exclude-opt-in", action="store_true", help="Exclude opt-in/local sources from --format names")
    parser.add_argument("--allow-opt-in", action="store_true", help="Allow --category to select opt-in sources")
    parser.add_argument("--check-engine", type=Path, help="Verify the actual Engine exposes the same complete catalog")
    parser.add_argument("--check-mono", type=Path, help="Verify the built monorepo CLI catalog without a database or caches")
    parser.add_argument("--grammar-sources", type=Path, help="Select required grammar source revisions from a TSV lock")
    parser.add_argument('--write-workflow-choices', action='store_true')
    parser.add_argument('--check-workflow-choices', action='store_true')
    args = parser.parse_args()
    catalog = load_catalog(args.recipes)
    if args.write_workflow_choices or args.check_workflow_choices:
        workflow_choices(catalog, args.write_workflow_choices)
    elif args.list_categories:
        print("\n".join(list_categories(catalog)))
    elif args.foundation:
        print("\n".join(category_sources(catalog, "foundation")))
    elif args.category:
        print("\n".join(category_sources(catalog, args.category, allow_opt_in=args.allow_opt_in)))
    elif args.grammar_sources:
        print(grammar_sources(catalog, args.recipes or recipe_root(), args.grammar_sources))
    elif args.check_mono:
        executable = args.check_mono.resolve()
        command = ["dotnet", str(executable)] if executable.suffix == ".dll" else [str(executable)]
        environment = dict(os.environ, LAPLACE_RECIPES=str(args.recipes or recipe_root()),
                           LAPLACE_TIER0="/no-catalog-cache", LAPLACE_HIGHWAY="/no-catalog-highway",
                           LAPLACE_PERFCACHE_BIN="/no-catalog-cache", LAPLACE_DB="host=invalid")
        actual = json.loads(subprocess.check_output(command + ["ingest", "catalog", "--json"], text=True, env=environment))
        if actual != catalog:
            raise ValueError("Monorepo and operator recipe catalogs differ")
        human = subprocess.check_output(command + ["ingest", "catalog"], text=True, env=environment)
        if any(source["name"] not in human for source in catalog["sources"]):
            raise ValueError("Human CLI catalog omits a declared source")
        print(f"Monorepo/operator catalog parity without caches or database: {len(catalog['sources'])} sources, {len(catalog['formats'])} formats")
    elif args.check_engine:
        native = json.loads(subprocess.check_output(
            [str(args.check_engine.resolve()), "ingest", "-r", str(args.recipes or recipe_root()), "--catalog"], text=True))
        if native != catalog:
            raise ValueError("Engine and operator recipe catalogs differ")
        print(f"Engine/operator catalog parity: {len(catalog['sources'])} sources, {len(catalog['formats'])} formats")
    elif args.journal_source:
        print(journal_source(args.journal_source, catalog))
    elif args.resolve:
        print(canonical_source(args.resolve, catalog))
    elif args.format == "names":
        selected = [s["name"] for s in catalog["sources"] if not (args.exclude_opt_in and s.get("opt_in"))]
        print("\n".join(selected))
    elif args.format == "markdown":
        print(markdown(catalog))
    else:
        print(json.dumps(catalog, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
