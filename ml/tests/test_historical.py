"""Historical features and the fallback order (report 6.3.3)."""
import numpy as np

from conftest import MONDAY_8
from historical import HistoricalLookup
from preparation import Traversals

T = MONDAY_8


def traversals(rows):
    seg, ts, dur = zip(*rows)
    return Traversals(np.array(seg), np.array(ts, dtype=float), np.array(dur, dtype=float))


def lookup(net, rows, min_count=2):
    return HistoricalLookup(net, "weekpart", 60, min_count).fit(traversals(rows))


def test_level0_uses_the_segment_and_time_group(net):
    h = lookup(net, [(1, T, 20), (1, T + 60, 30), (1, T + 5 * 3600, 90)])   # two at 08:xx, one at 13:xx
    value, level, group_count, segment_count = h.lookup([1], [T + 600])
    assert level.tolist() == [0]
    assert value.tolist() == [25.0]          # mean of the two 08:xx observations
    assert group_count.tolist() == [2] and segment_count.tolist() == [3]


def test_level1_falls_back_to_the_segment_mean(net):
    h = lookup(net, [(1, T, 20), (1, T + 5 * 3600, 40)])     # only one observation per hour
    value, level, *_ = h.lookup([1], [T])
    assert level.tolist() == [1]
    assert value.tolist() == [30.0]


def test_level2_uses_the_road_type_speed(net):
    # fid 2 (residential, 300 m) never observed; fid 1 (residential, 200 m) driven at 10 m/s
    h = lookup(net, [(1, T, 20), (1, T + 60, 20)])
    value, level, *_ = h.lookup([2], [T])
    assert level.tolist() == [2]
    np.testing.assert_allclose(value, [300 / 10])


def test_level3_uses_the_fixed_average_speed(net):
    # fid 5 is of type 'unknown', which has no observations at all
    h = lookup(net, [(1, T, 20), (0, T, 20)])
    value, level, *_ = h.lookup([5], [T])
    assert level.tolist() == [3]
    fixed_speed = (200 + 100) / (20 + 20)
    np.testing.assert_allclose(h.fixed_speed, fixed_speed)
    np.testing.assert_allclose(value, [50 / fixed_speed])


def test_leave_one_out_never_uses_the_own_observation(net):
    h = lookup(net, [(1, T, 10), (1, T + 60, 30), (1, T + 120, 50)])
    value, level, group_count, _ = h.lookup([1], [T], own_duration=np.array([10.0]))
    assert level.tolist() == [0]
    assert group_count.tolist() == [2]
    assert value.tolist() == [40.0]          # (30 + 50) / 2, the 10 s observation is left out


def test_weekday_and_weekend_are_separate_groups(net):
    saturday = T + 5 * 86400
    h = lookup(net, [(1, T, 20), (1, T + 60, 20), (1, saturday, 60), (1, saturday + 60, 60)])
    weekday_value, *_ = h.lookup([1], [T + 7 * 86400])       # next Monday 08:00
    weekend_value, *_ = h.lookup([1], [saturday + 7 * 86400])
    assert weekday_value.tolist() == [20.0] and weekend_value.tolist() == [60.0]


def test_save_and_load_give_the_same_answers(net, tmp_path):
    h = lookup(net, [(1, T, 20), (1, T + 60, 30), (0, T, 12)])
    h.save(tmp_path / "hist.npz")
    loaded = HistoricalLookup.load(tmp_path / "hist.npz", net)
    for a, b in zip(h.lookup([0, 1, 2, 5], [T] * 4), loaded.lookup([0, 1, 2, 5], [T] * 4)):
        np.testing.assert_allclose(a, b)
