"""Offline dev21 join decision models, not an installation, disconnection or game replay.

Hand transcription of four static decisions at b85b67b. Symbolic names stand for
object identities. Only the old Windows fixture is archived evidence; the alternative
policy and all extra trajectories are hypotheses, not proof of C# equivalence.
"""
from dataclasses import dataclass, replace
from itertools import permutations, product
from pathlib import Path

ARCHIVE = Path(__file__).resolve().parents[2] / 'docs/bench-data/ra-100-ntcs/dev21-join-offline.txt'
HEADERS = (
    'game=1.15.41.0 mod=1.0.0',
    'build=v11541-dev-1000-21 update=S27E1EFE4815395FCEED87D3A7A04A2831C16FBBEA6B33E23F1CD3EB4E0CF5E9B dev21UpdateMatch=False',
    'init=SDE3CD0288B7175E82C6B61D86FCBD1AED226645C38ADEC477A6613B975F61337',
)
FIRST, MINIMUM = 60000, 24576
WATER, LAST = FIRST - 1, (FIRST + MINIMUM - 1) & 0xffff
OBSERVATIONS = ('shortOwner', 'shortNoLink', 'newLink', 'sameConnection', 'absent')


def require(condition, context):
    if not condition:
        raise AssertionError(context)


@dataclass(frozen=True)
class Client:
    key: str = 'j'
    link: str | None = 'a'
    playing: bool = True
    syncing: bool = True
    first: int = FIRST
    end: int = 600
    deadline: float = 100
    ack: int = 0


JOIN = Client()
LIVE = Client('h', 'b', syncing=False, ack=LAST - 257)


@dataclass(frozen=True)
class Frame:
    time: float
    clients: tuple[Client, ...]
    owner: str | None = None
    water: int = WATER


# JoinSafety.cs:13-20. One shared row per Client, not separate phase tables.
@dataclass
class Progress:
    first: int = 0
    end: int = 0
    ack: int = 0
    since: float = 0
    last: float = 0
    deadline: float = 0
    advanced: float = 0
    tracking_live: bool = False


# One pool of synthetic event IDs. Only the fixture with a broken entry needs a copy.
EVENTS = tuple((FIRST + i) & 0xffff for i in range(65536))
QUEUE = EVENTS[:MINIMUM]


def pinned(live, first, water, latest, healthy_ack):
    # JoinSafety.cs:139-151. Check actual entries, not just the distance of IDs.
    n = len(live)
    if not MINIMUM <= n < 65536 or water != ((first - 1) & 0xffff):
        return False
    start = n - 1 - ((latest - first) & 0xffff)
    if start < 0 or not MINIMUM <= n - start < 32768:
        return False
    peer = n - 1 - ((latest - healthy_ack) & 0xffff)
    if peer < start or peer < n - 257:
        return False
    # The immutable default queue has exactly MINIMUM items and one possible suffix.
    if live is QUEUE and first == FIRST:
        return DEFAULT_CONTIGUOUS
    return all(live[i] == ((first + i - start) & 0xffff) for i in range(start, n))


DEFAULT_CONTIGUOUS = all(value == ((FIRST + i) & 0xffff) for i, value in enumerate(QUEUE))


class Baseline:
    def __init__(self):
        self.rows = {}

    def stalled(self, c, now):
        # JoinSafety.cs:99-118. History completion uses ordinary integer comparison.
        if (not c.playing or not c.syncing or c.end == 0 or c.ack >= c.end
                or not now < c.deadline):
            self.rows.pop(c.key, None)
            return False
        row = self.rows.setdefault(c.key, Progress())
        if (row.deadline != c.deadline or row.first != c.first or row.end != c.end
                or row.ack != c.ack or now < row.last or now - row.last > 2):
            row.tracking_live = False
            row.deadline, row.first, row.end, row.ack = c.deadline, c.first, c.end, c.ack
            row.since = now
        row.last = now
        return now - row.since >= 10

    def moving(self, c, now):
        # JoinSafety.cs:120-137. A regression does not erase a recent advance.
        row = self.rows.setdefault(c.key, Progress())
        if not row.tracking_live or now < row.last or now - row.last > 2:
            row.tracking_live = True
            row.advanced = float('-inf')
            row.deadline = 0
        else:
            delta = (c.ack - row.ack) & 0xffff
            if 0 < delta < 32768:
                row.advanced = now
        row.last, row.ack = now, c.ack
        return now - row.advanced <= 2

    def blocker(self, frame):
        # JoinSafety.cs:161-175. Skipped rows survive; last witness, first blocker.
        # L153-159 and L177-186 are NOT invoked: no frame means no observation.
        healthy = None
        for peer in frame.clients:
            if (peer.playing and not peer.syncing and peer.link is not None
                    and self.moving(peer, frame.time) and ((LAST - peer.ack) & 0xffff) <= 256):
                healthy = peer
        for c in frame.clients:
            if (not c.syncing or c.link is None or c.link == frame.owner
                    or not self.stalled(c, frame.time)):
                continue
            if healthy and pinned(QUEUE, c.first, frame.water, LAST, healthy.ack):
                return c.key
        return None


class Candidate(Baseline):
    """Hypothesis: discard ineligible generations; return a set, never an action."""
    def __init__(self, *, allow_same_connection=False, allow_owner_witness=True,
                 clear_on_shared_connection=False):
        super().__init__()
        self.generations = {}
        self.allow_same = allow_same_connection
        self.allow_owner = allow_owner_witness
        self.clear_shared = clear_on_shared_connection

    def select(self, frame):
        eligible = {}
        for c in frame.clients:
            if not c.playing or c.link is None or (c.syncing and c.link == frame.owner):
                continue
            if self.clear_shared and any(p.key != c.key and p.link == c.link for p in frame.clients):
                continue
            eligible[c.key] = (c.link, c.syncing)
        # Forget missing rows too. A -> B -> A cannot revive the first A.
        self.rows = {k: row for k, row in self.rows.items()
                     if k in eligible and self.generations[k] == eligible[k]}
        self.generations = eligible
        witnesses, joiners = [], []
        for c in frame.clients:
            if c.key not in eligible:
                continue
            if c.syncing:
                if self.stalled(c, frame.time):
                    joiners.append(c)
            elif (self.moving(c, frame.time) and ((LAST - c.ack) & 0xffff) <= 256
                  and (self.allow_owner or c.link != frame.owner)):
                witnesses.append(c)
        return {c.key for c in joiners if any(
            (self.allow_same or h.link != c.link) and pinned(QUEUE, c.first, frame.water, LAST, h.ack)
            for h in witnesses)}


def fixture(mode):
    # JoinGuardRegression.cs:152-182, including the missing *call*, not an empty list.
    for t in range(11):
        if mode == 'absent' and t == 9:
            continue
        j, h = JOIN, LIVE
        owner = 'a' if mode == 'owner' or (mode == 'shortOwner' and t == 9) else None
        if mode == 'sameConnection':
            h = replace(h, link='a')
        elif mode == 'noLink':
            h = replace(h, link=None)
        elif mode == 'notInGame':
            h = replace(h, playing=False)
        elif mode == 'alsoSyncing':
            h = replace(h, syncing=True)
        lag = 257 if mode == 'lag257' else 256
        h = replace(h, ack=LAST - lag - int(t < 9 or mode == 'motionless'))
        if mode == 'newLink' and t >= 9:
            j = replace(j, link='new')
        elif mode == 'newClient' and t >= 9:
            j = replace(j, key='new', link='new')
        elif t == 9:
            if mode == 'shortNoLink':
                j = replace(j, link=None)
            elif mode == 'shortLive':
                j = replace(j, syncing=False)
            elif mode == 'shortOutOfGame':
                j = replace(j, playing=False)
        yield Frame(t, (j, h), owner, FIRST if mode == 'badWater' else WATER)


def pick(mode):
    model = Baseline()
    for frame in fixture(mode):
        result = model.blocker(frame)
        require(result is None or (frame.time == 10 and result == frame.clients[0].key), mode)
    return result is not None


def predictions():
    # JoinGuardRegression.cs:64-97. Each fresh model stands for a distinct new Client.
    def primed():
        model = Baseline()
        for t in range(0, 9, 2):
            require(not model.stalled(JOIN, t), 'early stall')
        return model

    checks = {}
    history = primed()
    checks['stall.before10'] = history.stalled(JOIN, 9.999)
    checks['stall.at10'] = history.stalled(JOIN, 10)
    checks['stall.gap2'] = primed().stalled(JOIN, 10)
    checks['stall.gapOver2'] = primed().stalled(JOIN, 10.001)
    rewind = primed()
    checks['stall.reverseTime'] = rewind.stalled(JOIN, 7.5)
    rewind.stalled(JOIN, 9)
    checks['stall.afterReverse'] = rewind.stalled(JOIN, 10)
    changes = dict(notInGame=dict(playing=False), live=dict(syncing=False), empty=dict(end=0),
                   complete=dict(ack=600), pastEnd=dict(ack=601), atTimeout=dict(deadline=10),
                   pastTimeout=dict(deadline=9), deadline=dict(deadline=101),
                   first=dict(first=FIRST + 1), end=dict(end=601), ack=dict(ack=1))
    for name, fields in changes.items():
        model = primed()
        checks['stall.' + name] = model.stalled(replace(JOIN, **fields), 10)
        checks['stall.restored.' + name] = model.stalled(JOIN, 10)
        for t in range(12, 19, 2):
            require(not model.stalled(JOIN, t), 'early restored stall: ' + name)
        checks['stall.rearmed.' + name] = model.stalled(JOIN, 20)

    # JoinGuardRegression.cs:98-119.
    for delta in (0, 1, 32767, 32768, 65535):
        model = Baseline()
        require(not model.moving(replace(LIVE, ack=65535), 0), 'early progress')
        checks[f'moving.delta{delta}'] = model.moving(replace(LIVE, ack=(65535 + delta) & 0xffff), 1)
    model = Baseline()
    for name, t, ack in [('first', 0, 0), ('progress', 1, 1), ('recentAt2', 3, 1),
                         ('recentOver2', 3.001, 1), ('gapOver2', 5.01, 2), ('afterGap', 6, 3),
                         ('previousProgressStillRecent', 7, 2), ('regressionDoesNotRefresh', 8.001, 2),
                         ('rollback', 7, 4)]:
        checks['moving.' + name] = model.moving(replace(LIVE, ack=ack), t)

    # JoinGuardRegression.cs:121-150.
    def window(name, count, *, skip=0, lag=0, water_offset=0, end_offset=0):
        first = (FIRST + skip) & 0xffff
        latest = (FIRST + count - 1 + end_offset) & 0xffff
        checks['pinned.' + name] = pinned(EVENTS[:count], first, (first - 1 + water_offset) & 0xffff,
                                          latest, (latest - lag) & 0xffff)

    window('pressureEntryOnly', 8192)
    window('belowMin', MINIMUM - 1)
    window('minWrapped', MINIMUM)
    window('maxSuffix', 32767)
    window('halfSpace', 32768)
    window('maxQueue', 65535, skip=65535 - MINIMUM)
    window('fullQueue', 65536, skip=65536 - MINIMUM)
    window('waterMismatch', MINIMUM, water_offset=1)
    window('negativeStart', MINIMUM, end_offset=1)
    window('shortSuffix', MINIMUM, skip=1)
    window('lag256', MINIMUM, lag=256)
    window('lag257', MINIMUM, lag=257)
    window('peerBeforeStart', MINIMUM, lag=MINIMUM)
    window('firstZeroWaterWrap', MINIMUM + 5536, skip=5536)
    broken = list(QUEUE)
    for name, value in [('null', None), ('duplicate', broken[13])]:
        broken[12] = value
        checks['pinned.' + name] = pinned(broken, FIRST, WATER, LAST, LAST)

    # JoinGuardRegression.cs:180-189. Observations are not assertions about safety.
    for name in ('lag256', 'owner', 'noLink', 'notInGame', 'alsoSyncing', 'motionless',
                 'lag257', 'badWater', 'newClient', 'shortLive', 'shortOutOfGame'):
        checks['blocker.' + name] = pick(name)
    return checks, {mode: pick(mode) for mode in OBSERVATIONS}


def verify_archive(text, expected):
    checks, observations = expected
    # Canonical row-by-row comparison also rejects duplicates, unknown fields and reordering.
    lines = [*HEADERS, 'check=static_only.uninstalled decision=True']
    lines.extend(f'check={key} decision={value}' for key, value in checks.items())
    lines.extend(f'observation={key} selected={value}' for key, value in observations.items())
    lines.append('check=static_only.uninstalledAfter decision=True')
    actual = text.splitlines()
    if len(actual) != len(lines):
        raise ValueError('archive length mismatch')
    for i, (got, wanted) in enumerate(zip(actual, lines), 1):
        if got != wanted:
            raise ValueError(f'archive mismatch at line {i}: expected {wanted}')


MODES = ('shortOwner', 'shortNoLink', 'newLink', 'linkBack', 'sameConnection',
         'healthySwitch', 'missing_from_clients', 'absent')


def trajectory(mode, at, owner_witness, reverse):
    for t in range(22):
        if mode == 'absent' and t == at:
            continue
        j = JOIN
        h = replace(LIVE, ack=LAST - 40 + t)
        if mode == 'healthySwitch' and t >= at:
            h = replace(h, link='new')
        owner = h.link if owner_witness else None
        if mode == 'shortOwner' and t == at:
            owner = j.link
        elif mode == 'shortNoLink' and t == at:
            j = replace(j, link=None)
        elif (mode == 'newLink' and t >= at) or (mode == 'linkBack' and t == at):
            j = replace(j, link='new')
        elif mode == 'sameConnection' and t >= at:
            # Share the joiner's link. A healthy owner on this link also owns the joiner.
            h = replace(h, link=j.link)
            owner = h.link if owner_witness else None
        peers = (j, h)
        if mode == 'missing_from_clients':
            idle = replace(LIVE, key='idle', link='idle', ack=LAST)
            peers = (h, idle) if t == at else (j, h, idle)
        yield Frame(t, peers[::-1] if reverse else peers, owner)


def lookback(history):
    """Independent suffix scan for the default policy, fixed 24576-event matrix only."""
    now = history[-1].time
    waiting, advancing = {}, set()
    for current in history[-1].clients:
        if not current.playing or current.link is None:
            continue
        first_time = previous_time = now
        newer = None
        for frame in reversed(history):
            old = next((p for p in frame.clients if p.key == current.key), None)
            if (old is None or not old.playing or old.link != current.link
                    or old.syncing != current.syncing or not 0 <= previous_time - frame.time <= 2):
                break
            if current.syncing:
                if (old.link == frame.owner or old.ack >= old.end or frame.time >= old.deadline
                        or (old.first, old.end, old.ack, old.deadline) !=
                           (current.first, current.end, current.ack, current.deadline)):
                    break
                first_time = frame.time
            elif newer is not None and now - previous_time <= 2:
                if 1 <= (newer.ack - old.ack) % 65536 <= 32767 and (LAST - current.ack) % 65536 <= 256:
                    advancing.add(current.link)
            newer, previous_time = old, frame.time
        if (current.syncing and now - first_time >= 10 and current.first == FIRST
                and history[-1].water == WATER):
            waiting[current.key] = current.link
    return {key for key, link in waiting.items() if advancing - {link}}


def matrix():
    traces = steps = 0
    for case in product(MODES, range(1, 10), (False, True), (False, True)):
        mode, at, _, _ = case
        model, history, hits = Candidate(), [], []
        for frame in trajectory(*case):
            history.append(frame)
            actual = model.select(frame)
            require(actual == lookback(history), (case, 'first differing prefix ends at', frame.time))
            if actual:
                hits.append(frame.time)
            steps += 1
        first = {'shortOwner': at + 11, 'shortNoLink': at + 11, 'newLink': at + 10,
                 'linkBack': at + 11, 'missing_from_clients': at + 11,
                 'sameConnection': None}.get(mode, 10)
        require(hits == ([] if first is None else list(range(first, 22))), (case, hits, first))
        traces += 1
    return traces, steps


def permutations_check():
    firsts = set()
    for order in permutations(range(3)):
        # Two waiters, one witness. Baseline returns early; candidate evaluates both.
        # One waiter, two witnesses. Only one witness is on a different link.
        for two_joiners in (True, False):
            baseline, candidate = Baseline(), Candidate()
            for t in range(11):
                h = replace(LIVE, ack=LAST - 10 + t)
                extra = replace(JOIN, key='k', link='c') if two_joiners else replace(h, key='alias', link='a')
                peers = (JOIN, h, extra)
                frame = Frame(t, tuple(peers[i] for i in order))
                result = baseline.blocker(frame)
                selected = candidate.select(frame)
                expected = {'j', 'k'} if two_joiners else {'j'}
                first = next(c.key for c in frame.clients if c.syncing)
                require(result == (first if t == 10 else None), ('baseline order', order, t))
                require(selected == (expected if t == 10 else set()), ('candidate order', order, t))
            if two_joiners:
                firsts.add(result)
    require(firsts == {'j', 'k'}, firsts)
    return 12


def variants():
    def selected(frames, **policy):
        model = Candidate(**policy)
        for frame in frames:
            result = model.select(frame)
        return 'j' in result

    observed = {name: selected(fixture(name)) for name in OBSERVATIONS}
    require(observed == {name: name == 'absent' for name in OBSERVATIONS}, observed)
    alias = [Frame(t, (JOIN, replace(LIVE, link='a', ack=LAST - 30 + t),
                       replace(LIVE, key='third', ack=LAST - 30 + t))) for t in range(22)]
    owner = [Frame(t, (JOIN, replace(LIVE, ack=LAST - 30 + t)), 'b') for t in range(22)]
    pairs = {}
    for name, frames, policy in [
        ('allow_same_connection=True', list(fixture('sameConnection')), dict(allow_same_connection=True)),
        ('allow_owner_witness=False', owner, dict(allow_owner_witness=False)),
        ('clear_on_shared_connection=True', alias, dict(clear_on_shared_connection=True)),
    ]:
        pairs[name] = (selected(frames), selected(frames, **policy))
    require(list(pairs.values()) == [(False, True), (True, False), (True, False)], pairs)
    return observed, pairs


def deltas():
    initial = replace(LIVE, ack=65535)
    for delta in range(65536):
        model = Baseline()
        model.moving(initial, 0)
        current = replace(LIVE, ack=(65535 + delta) % 65536)
        require(model.moving(current, 1) == (1 <= delta <= 32767), ('delta', delta))
    return 65536


def main():
    expected = predictions()
    verify_archive(ARCHIVE.read_text(encoding='ascii'), expected)
    print('dev21 Windows archive: 80 modeled checks (39/14/16/11); 2 uninstalled markers archive-only')
    print('Baseline observations (not passes):', expected[1])
    observed, pairs = variants()
    print('Hypothetical selections at t=10:', observed)
    print('Unresolved: absent t=9 and a legitimate 8->10 interval are indistinguishable.')
    print('Default vs variant, final selection (same link t=10; owner / shared+third t=21):', pairs)
    traces, steps = matrix()
    print(f'Matrix: {traces} traces, {steps} observed frames; t=0..21, change=1..9, owner x order, modes={MODES}')
    print('Three-client permutations (2 layouts x 6):', permutations_check(), '; baseline first varies, sets invariant')
    print('Moving deltas from 0xffff (0..65535):', deltas())
    print('Synthetic Python only; no C# execution, installation, real reconnect or disconnect evidence.')


if __name__ == '__main__':
    main()
