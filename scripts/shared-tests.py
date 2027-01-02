#!/usr/bin/env python3
"""The tests on GitHub's machines (.github/workflows/tests.yml): shares the built suites out, runs one share, and says how they went.

  share FOLDER [ONLY]  lists every test of every suite in tests/ and shares them out by class: a list for each share, and the matrix on stdout.
                       ONLY is for some of the suites: "mise" is all of Mise's, "mise+foyer.e2e" Mise's and Foyer's in a browser, "unit" all of the quick ones
  run FOLDER SHARE     runs one share, and fails if a test of its list didn't run
  say FOLDER RESULTS   every suite's counts and what failed, as Markdown; fails unless every listed test ran and passed
"""
import collections, concurrent.futures, glob, json, os, re, subprocess, sys
import xml.etree.ElementTree as ET

# How many shares a suite is run as, where one would take too long. A new suite is found by itself, and run as one.
SHARES = {
    "Feeding.Module.Tests": 2, "Foyer.IntegrationTests": 2, "Prospera.IntegrationTests": 6,
    "Feeding.Module.EndToEndTests": 3, "Mise.EndToEndTests": 4, "Prospera.EndToEndTests": 3,
}
SECONDS = "tests/seconds.txt"   # how long a class takes there, for even shares; a class that isn't in it counts a second a test


def suite_dll(suite):
    return f"tests/{suite}/bin/Debug/net11.0/{suite}.dll"


def method(test):
    """A test's name without what it was given: Some.Tests.PageTests.It_opens(script: True) is Some.Tests.PageTests.It_opens."""
    return test.split("(", 1)[0]


def owner(test):
    return method(test).rpartition(".")[0]


def read(path):
    with open(path, encoding="utf-8") as f:
        return f.read().splitlines()


def wanted(suite, only):
    """Whether a suite is one of those asked for: every word between the dots of one of them is in its name."""
    name = suite.lower().replace("endtoend", "e2e").replace("feeding.module.tests", "feeding.integration")
    return not only or any(all(word in name for word in one.split(".")) for one in only.lower().split("+"))


def share(folder, only=""):
    os.makedirs(folder, exist_ok=True)
    took = {c: float(s) for s, c in (line.split() for line in read(SECONDS))} if os.path.exists(SECONDS) else {}
    jobs = []
    suites = sorted(os.path.basename(project)[:-len(".csproj")] for project in glob.glob("tests/*Tests/*.csproj"))
    if not all(one and any(wanted(suite, one) for suite in suites) for one in only.split("+") if only):
        sys.exit(f"Not every part of '{only}' is a suite. There are: " + ", ".join(suites))
    suites = [suite for suite in suites if wanted(suite, only)]
    with concurrent.futures.ThreadPoolExecutor(os.cpu_count()) as pool:
        lists = list(pool.map(lambda suite: subprocess.run(["dotnet", "test", suite_dll(suite), "--list-tests"], capture_output=True, text=True), suites))
    for suite, said in zip(suites, lists):
        tests = [line.strip() for line in said.stdout.splitlines() if line.startswith("    ")]
        if said.returncode or not tests:
            sys.exit(f"{suite}: its tests can't be listed.\n{said.stdout[-3000:]}{said.stderr[-3000:]}")
        classes = collections.defaultdict(list)
        for test in tests:
            classes[owner(test)].append(test)
        # The longest class first, each to the share with least to do.
        shares = [[0.0, []] for _ in range(SHARES.get(suite, 1))]
        cost = {c: took.get(c, len(t)) for c, t in classes.items()}
        for c in sorted(classes, key=lambda c: (-cost[c], c)):
            least = min(shares, key=lambda s: s[0])
            least[0] += cost[c]
            least[1] += classes[c]
        if sum(len(s[1]) for s in shares) != len(tests) or not all(s[1] for s in shares):
            sys.exit(f"{suite}: {len(tests)} tests don't go into {len(shares)} shares.")
        for n, (seconds, mine) in enumerate(shares, 1):
            name = suite if len(shares) == 1 else f"{suite}-{n}"
            with open(f"{folder}/{name}.txt", "w", encoding="utf-8") as f:
                f.write("\n".join(mine) + "\n")
            jobs.append({"share": name, "browser": "EndToEnd" in suite, "seconds": seconds})
    # The longest first: there are only so many machines at once.
    jobs.sort(key=lambda j: -j["seconds"])
    print(json.dumps({"include": [{"share": j["share"], "browser": j["browser"]} for j in jobs]}))


def results(path):
    """Each test that a .trx says was run: its name, how it went, and what it said if it failed."""
    space = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
    for one in ET.parse(path).getroot().iterfind("t:Results/t:UnitTestResult", space):
        why = [one.findtext(f"t:Output/t:ErrorInfo/t:{part}", "", space) for part in ("Message", "StackTrace")]
        yield one.get("testName"), one.get("outcome"), "\n".join(w for w in why if w)


def missing(listed, ran):
    """What was listed and didn't run. By method, and how many of each: a test given today's date has another name tomorrow."""
    had = collections.Counter(method(t) for t in ran)
    return [f"{m} ({n} listed, {had[m]} ran)" for m, n in collections.Counter(method(t) for t in listed).items() if had[m] < n]


def run(folder, name):
    suite = re.sub(r"-\d+$", "", name)
    listed = read(f"{folder}/{name}.txt")
    command = ["dotnet", "test", suite_dll(suite), "--results-directory", "results", "--logger", f"trx;LogFileName={name}.trx", "--logger", "console;verbosity=normal"]
    if name != suite:
        command += ["--filter", "|".join(f"FullyQualifiedName~{c}." for c in sorted({owner(t) for t in listed}))]
    code = subprocess.run(command).returncode
    sys.stdout.flush()
    trx = f"results/{name}.trx"
    left = missing(listed, [t for t, _, _ in results(trx)]) if os.path.exists(trx) else ["any of them"]
    if left:
        sys.exit(f"{name} didn't run " + "\n  ".join(left))
    sys.exit(code)


def say(folder, results_folder):
    good = True
    table = ["| Suite | Passed | Failed | Skipped | Not run |", "|---|---:|---:|---:|---:|"]
    failures = []
    suites = collections.defaultdict(list)
    for path in sorted(glob.glob(f"{folder}/*.txt")):
        suites[re.sub(r"-\d+$", "", os.path.basename(path)[:-4])].append(path)
    if not suites:
        sys.exit("No test was shared out.")
    for suite, paths in suites.items():
        listed, ran = [], []
        for path in paths:
            listed += read(path)
            trx = f"{results_folder}/{os.path.basename(path)[:-4]}.trx"
            ran += list(results(trx)) if os.path.exists(trx) else []
        count = collections.Counter(outcome for _, outcome, _ in ran)
        passed, skipped = count["Passed"], count["NotExecuted"]
        failed = len(ran) - passed - skipped
        left = missing(listed, [t for t, _, _ in ran])
        good = good and not failed and not left
        table.append(f"| {suite} | {passed} | {failed} | {skipped} | {len(left)} |")
        for test, outcome, why in ran:
            if outcome not in ("Passed", "NotExecuted"):
                # Four spaces make it plain text to Markdown, whatever is in it.
                failures += [f"#### {suite}", "", f"    {test}", *("    " + line for line in why[:4000].splitlines()), ""]
        if left:
            failures += [f"#### {suite}: not run", "", *(f"    {one}" for one in left[:50]), ""]
    print("\n".join(table + [""] + failures)[:900_000])
    sys.exit(0 if good else 1)


if __name__ == "__main__":
    os.chdir(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
    {"share": share, "run": run, "say": say}[sys.argv[1]](*sys.argv[2:])
