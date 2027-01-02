#!/usr/bin/env python3
"""The tests on GitHub's machines (.github/workflows/tests.yml): shares the built suites out, runs one share, and says how they went.

  share FOLDER [ONLY]  lists every test of every suite in tests/ and shares them out by class (a long one by method): a list for each share, and the matrix on stdout.
                       ONLY is for some of the suites: "mise" is all of Mise's, "mise+foyer.e2e" Mise's and Foyer's in a browser, "unit" all of the quick ones
  run FOLDER SHARE     runs one share, and fails if a test of its list didn't run
  say FOLDER RESULTS   every suite's counts and what failed, as Markdown; fails unless every listed test ran and passed
  learn RESULTS        writes tests/seconds.txt again, from the unpacked results of a whole run
"""
import collections, concurrent.futures, datetime, glob, json, math, os, re, subprocess, sys
import xml.etree.ElementTree as ET

# How long the tests of one share may take: what it takes to begin one (a minute or so) comes on top, and there are only some twenty machines
# at once for all the branches there are. A suite that takes longer is cut up, and short ones go together. A new suite is found by itself.
SHARE_SECONDS = 720
# How long each class takes there, the tests beside it counted in. It only makes the shares even: a class that isn't in it counts as its suite's
# others do. Made again from a run's results with "learn".
SECONDS = "tests/seconds.txt"
# A class's tests run one after another, so one that takes longer than this is shared out by its methods: otherwise all would wait for it.
LONG_CLASS = 180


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
    took = {c: float(s) for s, c in (line.split() for line in read(SECONDS))} if os.path.exists(SECONDS) else {}
    suites = sorted(os.path.basename(project)[:-len(".csproj")] for project in glob.glob("tests/*Tests/*.csproj"))
    if not all(one and any(wanted(suite, one) for suite in suites) for one in only.split("+") if only):
        sys.exit(f"Not every part of '{only}' is a suite. There are: " + ", ".join(suites))
    suites = [suite for suite in suites if wanted(suite, only)]
    with concurrent.futures.ThreadPoolExecutor(os.cpu_count()) as pool:
        lists = list(pool.map(lambda suite: subprocess.run(["dotnet", "test", suite_dll(suite), "--list-tests"], capture_output=True, text=True), suites))
    os.makedirs(folder)
    pieces = []   # seconds, suite, which of how many, tests
    for suite, said in zip(suites, lists):
        tests = [line.strip() for line in said.stdout.splitlines() if line.startswith("    ")]
        if said.returncode or not tests:
            sys.exit(f"{suite}: its tests can't be listed.\n{said.stdout[-3000:]}{said.stderr[-3000:]}")
        classes = collections.defaultdict(list)
        for test in tests:
            classes[owner(test)].append(test)
        known = [c for c in classes if c in took]
        each = sum(took[c] for c in known) / sum(len(classes[c]) for c in known) if known else 1
        cost, units = {}, collections.defaultdict(list)   # a unit is a class, or a method of a long one
        for c, mine in classes.items():
            seconds = took.get(c, each * len(mine))
            for test in mine:
                unit = method(test) if seconds > LONG_CLASS else c
                units[unit].append(test)
                cost[unit] = cost.get(unit, 0) + seconds / len(mine)
        parts = min(len(units), math.ceil(sum(cost.values()) / SHARE_SECONDS) or 1)
        shares = [[0.0, []] for _ in range(parts)]
        # The longest first, each to the one with least to do.
        for unit in sorted(units, key=lambda u: (-cost[u], u)):
            least = min(shares, key=lambda s: (s[0], len(s[1])))
            least[0] += cost[unit]
            least[1] += units[unit]
        if sum(len(s[1]) for s in shares) != len(tests) or not all(s[1] for s in shares):
            sys.exit(f"{suite}: {len(tests)} tests don't go into {parts} shares.")
        whole = collections.Counter(owner(t) for t in tests)
        pieces += [(seconds, suite, n if parts > 1 else 0, mine, whole) for n, (seconds, mine) in enumerate(shares, 1)]

    # The longest first, and the short ones where there's room. Those with a browser keep to themselves: it takes a while to fetch.
    jobs = []
    for piece in sorted(pieces, key=lambda p: (-p[0], p[1], p[2])):
        browser = "EndToEnd" in piece[1]
        room = [j for j in jobs if j["browser"] == browser and j["seconds"] + piece[0] <= SHARE_SECONDS and piece[1] not in j["suites"]]
        if room:
            job = max(room, key=lambda j: j["seconds"])
        else:
            jobs.append(job := {"browser": browser, "seconds": 0.0, "suites": [], "names": []})
        job["seconds"] += piece[0]
        job["suites"].append(piece[1])
        job["names"].append(re.sub(r"(\.Module)?\.?Tests$", "", piece[1].replace("EndToEndTests", "EndToEnd")) + (f" {piece[2]}" if piece[2] else ""))
        number = next(n for n, j in enumerate(jobs, 1) if j is job)
        os.makedirs(f"{folder}/{number}", exist_ok=True)
        with open(f"{folder}/{number}/{piece[1]}.txt", "w", encoding="utf-8") as f:
            f.write("\n".join(piece[3]) + "\n")
        # Whole classes by their name, and of one that's shared out each method by its own.
        here = collections.Counter(owner(t) for t in piece[3])
        names = {f"FullyQualifiedName~{owner(t)}." if here[owner(t)] == piece[4][owner(t)] else f"FullyQualifiedName={method(t)}" for t in piece[3]}
        with open(f"{folder}/{number}/{piece[1]}.filter", "w", encoding="utf-8") as f:
            f.write("|".join(sorted(names)))
    print(json.dumps({"include": [{"share": n, "name": ", ".join(j["names"]), "browser": j["browser"], "minutes": round(j["seconds"] / 60, 1)} for n, j in enumerate(jobs, 1)]}))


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


def run(folder, number):
    """One suite after another. Its results go in results/<share>/, with the list they're held against."""
    bad = []
    for path in sorted(glob.glob(f"{folder}/{number}/*.txt")):
        suite, listed = os.path.basename(path)[:-4], read(path)
        trx = f"results/{number}/{suite}.trx"
        command = ["dotnet", "test", suite_dll(suite), "--results-directory", f"results/{number}", "--logger", f"trx;LogFileName={suite}.trx", "--logger", "console;verbosity=normal",
                   "--filter", read(path[:-4] + ".filter")[0]]
        if suite == "Prospera.IntegrationTests":
            # Its own setting is half the processors, for a machine with many.
            command += ["--", f"xUnit.MaxParallelThreads={os.cpu_count()}"]
        code = subprocess.run(command).returncode
        left = missing(listed, [t for t, _, _ in results(trx)]) if os.path.exists(trx) else ["any of them"]
        if left:
            print(f"{suite} didn't run " + "\n  ".join(left))
        if left or code:
            bad.append(suite)
        sys.stdout.flush()
    if bad or not glob.glob(f"results/{number}/*.trx"):
        sys.exit("Not good: " + (", ".join(bad) or "nothing ran"))


def say(folder, results_folder):
    good = True
    table = ["| Suite | Passed | Failed | Skipped | Not run |", "|---|---:|---:|---:|---:|"]
    failures = []
    suites = collections.defaultdict(list)
    for path in sorted(glob.glob(f"{folder}/*/*.txt")):
        suites[os.path.basename(path)[:-4]].append(path)
    if not suites:
        sys.exit("No test was shared out.")
    for suite, paths in sorted(suites.items()):
        listed, ran = [], []
        for path in paths:
            listed += read(path)
            trx = f"{results_folder}/{os.path.relpath(path, folder)[:-4]}.trx"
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


def learn(results_folder):
    """Writes down how long each class took, from the results of a whole run: each share's own length, divided as its classes' tests took."""
    took = collections.Counter()
    for path in glob.glob(f"{results_folder}/**/*.trx", recursive=True):
        root = ET.parse(path).getroot()
        space = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
        times = root.find("t:Times", space)
        long = (datetime.datetime.fromisoformat(times.get("finish")) - datetime.datetime.fromisoformat(times.get("start"))).total_seconds()
        mine = collections.Counter()
        for one in root.iterfind("t:Results/t:UnitTestResult", space):
            h, m, s = one.get("duration", "0:0:0").split(":")
            mine[owner(one.get("testName"))] += int(h) * 3600 + int(m) * 60 + float(s)
        for c, seconds in mine.items():
            took[c] += seconds * long / (sum(mine.values()) or 1)
    with open(SECONDS, "w", encoding="utf-8") as f:
        f.writelines(f"{seconds:.0f} {c}\n" for c, seconds in sorted(took.items()))


if __name__ == "__main__":
    os.chdir(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
    {"share": share, "run": run, "say": say, "learn": learn}[sys.argv[1]](*sys.argv[2:])
