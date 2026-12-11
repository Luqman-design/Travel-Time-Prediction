"""Data preparation (report 6.3.1 and 6.3.4)."""
import numpy as np

import config
from conftest import MONDAY_8, local_ts, make_trips
from preparation import (clean_trips, interior_traversals, local_time_parts, route_fractions,
                         split_trips, trim_to_trip_window)

T = MONDAY_8


def good_trip(**kw):
    """1 -> 2 -> 3 -> 4 along fids 0, 1, 2, fully inside the trip window."""
    t = dict(start=T, end=T + 60, start_off=50, end_off=150,
             segs=[(0, T - 5, 15), (1, T + 10, 20), (2, T + 30, 40)])
    t.update(kw)
    return t


def test_local_time_parts_reads_timestamps_as_beijing_time():
    minute, weekday = local_time_parts([local_ts(2009, 3, 2, 8, 30), local_ts(2009, 3, 7, 23, 59)])
    assert minute.tolist() == [8 * 60 + 30, 23 * 60 + 59]
    assert weekday.tolist() == [0, 5]          # Monday, Saturday


def test_trim_keeps_only_segments_overlapping_the_trip():
    trips = make_trips([dict(start=T, end=T + 100, segs=[
        (4, T - 200, 50),    # ends before the trip starts -> dropped
        (0, T - 50, 100),    # contains the start           -> kept
        (1, T + 50, 30),     # inside                       -> kept
        (2, T + 80, 40),     # contains the end             -> kept
        (3, T + 120, 30),    # entered after the trip ended -> dropped
    ])])
    trimmed, dropped = trim_to_trip_window(trips)
    assert dropped == 2
    assert trimmed.edge_id.tolist() == [0, 1, 2]
    assert trimmed.edge_ptr.tolist() == [0, 3]


def test_clean_keeps_a_valid_trip(net):
    cleaned, report = clean_trips(make_trips([good_trip()]), net)
    assert cleaned.n == 1
    assert report["trips_out"] == 1


def test_clean_removes_disconnected_matches(net):
    bad = good_trip(segs=[(0, T - 5, 15), (2, T + 10, 40)])    # 1->2 then 3->4: gap
    cleaned, report = clean_trips(make_trips([good_trip(), bad]), net)
    assert cleaned.n == 1
    assert report["removed_disconnected"] == 1


def test_clean_removes_non_increasing_timestamps(net):
    bad = good_trip(segs=[(0, T - 5, 15), (1, T - 10, 20), (2, T + 30, 40)])
    cleaned, report = clean_trips(make_trips([good_trip(), bad]), net)
    assert cleaned.n == 1
    assert report["removed_non_increasing_time"] == 1


def test_clean_removes_unknown_segments(net):
    bad = good_trip(segs=[(0, T - 5, 15), (99, T + 10, 20)])
    cleaned, report = clean_trips(make_trips([good_trip(), bad]), net)
    assert cleaned.n == 1
    assert report["removed_unknown_segment"] == 1


def test_clean_removes_duplicate_trips(net):
    cleaned, report = clean_trips(make_trips([good_trip(), good_trip()]), net)
    assert cleaned.n == 1
    assert report["removed_duplicate"] == 1


def test_interior_traversals_skip_first_last_and_implausible_speed(net):
    trips = make_trips([
        good_trip(),                                                     # interior: fid 1 only
        good_trip(start=T + 1000, end=T + 1100, segs=[
            (0, T + 995, 15), (1, T + 1010, 1), (2, T + 1011, 40), (3, T + 1051, 60)]),
    ])                                   # fid 1 at 200 m / 1 s = 200 m/s -> implausible
    trav, info = interior_traversals(trips, net)
    assert trav.segment.tolist() == [1, 2]
    assert trav.duration.tolist() == [20, 40]
    assert info["excluded_implausible_speed"] == 1
    assert (net.length[trav.segment] / trav.duration <= config.MAX_PLAUSIBLE_SPEED_MS).all()


def test_split_files_follows_the_dataset_files():
    trips = make_trips([good_trip(dataset=d) for d in [0, 1, 2, 0]])
    split = split_trips(trips, "files")
    assert split["train"].tolist() == [True, False, False, True]
    assert split["valid"].tolist() == [False, True, False, False]
    assert split["test"].tolist() == [False, False, True, False]


def test_split_chronological_uses_departure_date():
    days = [local_ts(2009, 3, 10, 12), local_ts(2009, 3, 19, 12), local_ts(2009, 3, 24, 12)]
    trips = make_trips([good_trip(start=d, end=d + 60, segs=[(0, d, 60)]) for d in days])
    split = split_trips(trips, "chronological")
    assert [split[k].tolist() for k in ("train", "valid", "test")] == [
        [True, False, False], [False, True, False], [False, False, True]]


def test_every_trip_is_in_exactly_one_subset():
    trips = make_trips([good_trip(dataset=d) for d in [0, 1, 2]])
    for mode in ("files", "chronological", "random"):
        split = split_trips(trips, mode)
        assert (split["train"].astype(int) + split["valid"] + split["test"] == 1).all()


def test_route_fractions_count_only_the_driven_part(net):
    # start 50 m into fid 0 (100 m), end 150 m into fid 2 (300 m)
    frac = route_fractions(make_trips([good_trip()]), net)
    np.testing.assert_allclose(frac, [0.5, 1.0, 0.5])
    # start and end on the same segment
    single = make_trips([dict(start=T, end=T + 10, start_off=100, end_off=250, segs=[(2, T, 30)])])
    np.testing.assert_allclose(route_fractions(single, net), [0.5])
