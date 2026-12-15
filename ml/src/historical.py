"""
Historical context per segment (report 6.3.3).

Observations are grouped by directed segment, day (7 weekdays, or weekday/weekend) and a
time-of-day interval. For a segment and an entry time the historical duration is taken from
the first level that has enough observations:

  level 0  mean duration of the segment in that day + time interval   (count >= min_count)
  level 1  overall mean duration of the segment                        (count >= min_count)
  level 2  segment length / historical average speed of its road type
  level 3  segment length / fixed average speed (overall historical average)

Interval width, day grouping and min_count are chosen on the validation data (tune()).
"""
from __future__ import annotations

import json

import numpy as np

import config
from data_access import RoadNetwork
from preparation import Traversals, local_time_parts

N_LEVELS = 4


class HistoricalLookup:
    def __init__(self, net: RoadNetwork, day_mode="dow", interval_min=60, min_count=3):
        self.net = net
        self.day_mode, self.interval_min, self.min_count = day_mode, int(interval_min), int(min_count)
        if self.min_count < 1:
            raise ValueError("min_count must be at least 1")
        self.n_days = 7 if day_mode == "dow" else 2
        self.per_day = 1440 // self.interval_min
        self.n_slots = self.n_days * self.per_day

    # ------------------------------------------------------------------ fitting
    def slot_of(self, ts):
        minute, weekday = local_time_parts(ts)
        day = weekday if self.day_mode == "dow" else (weekday >= 5).astype(np.int64)
        return day * self.per_day + minute // self.interval_min

    def fit(self, trav: Traversals):
        seg, dur = trav.segment.astype(np.int64), trav.duration
        keys = seg * self.n_slots + self.slot_of(trav.entry_ts)
        self.keys, inv = np.unique(keys, return_inverse=True)
        self.key_sum = np.bincount(inv, weights=dur)
        self.key_cnt = np.bincount(inv).astype(np.int64)
        E = self.net.n_edges
        self.seg_sum = np.bincount(seg, weights=dur, minlength=E)
        self.seg_cnt = np.bincount(seg, minlength=E).astype(np.int64)
        length = self.net.length[seg]
        cls = self.net.road_class[seg].astype(np.int64)
        C = len(config.HIGHWAY_CLASSES)
        cl_len = np.bincount(cls, weights=length, minlength=C)
        cl_dur = np.bincount(cls, weights=dur, minlength=C)
        self.class_speed = np.where(cl_dur > 0, cl_len / np.maximum(cl_dur, 1e-9), np.nan)
        self.fixed_speed = float(length.sum() / dur.sum())  # m/s
        return self

    # ------------------------------------------------------------------ lookup
    def lookup(self, segment_ids, entry_times, own_duration=None):
        """
        Returns (historical duration s, fallback level 0-3, slot count, segment count).
        own_duration: for training rows, the row's own duration is removed from the sums
        (leave-one-out), so a training example never sees its own target.
        """
        segment_ids = np.asarray(segment_ids, dtype=np.int64)
        keys = segment_ids * self.n_slots + self.slot_of(entry_times)
        position = np.minimum(np.searchsorted(self.keys, keys), len(self.keys) - 1)
        found = self.keys[position] == keys
        slot_sum = np.where(found, self.key_sum[position], 0.0)
        slot_count = np.where(found, self.key_cnt[position], 0)
        segment_sum = self.seg_sum[segment_ids].copy()
        segment_count = self.seg_cnt[segment_ids].copy()
        if own_duration is not None:
            slot_sum, slot_count = slot_sum - own_duration, slot_count - 1
            segment_sum, segment_count = segment_sum - own_duration, segment_count - 1
        length = self.net.length[segment_ids]
        road_type_value = length / self.class_speed[self.net.road_class[segment_ids]]

        level = np.full(len(segment_ids), 3)
        value = length / self.fixed_speed
        has_road_type = np.isfinite(road_type_value)
        level[has_road_type] = 2
        value[has_road_type] = road_type_value[has_road_type]
        has_segment = segment_count >= self.min_count
        level[has_segment] = 1
        value[has_segment] = segment_sum[has_segment] / segment_count[has_segment]
        has_slot = slot_count >= self.min_count
        level[has_slot] = 0
        value[has_slot] = slot_sum[has_slot] / slot_count[has_slot]
        return value, level, np.maximum(slot_count, 0), np.maximum(segment_count, 0)

    # ------------------------------------------------------------------ storage
    def save(self, path):
        np.savez_compressed(
            path, keys=self.keys, key_sum=self.key_sum, key_cnt=self.key_cnt, seg_sum=self.seg_sum,
            seg_cnt=self.seg_cnt, class_speed=self.class_speed, fixed_speed=self.fixed_speed,
            settings=json.dumps({"day_mode": self.day_mode, "interval_min": self.interval_min,
                                 "min_count": self.min_count}))

    @classmethod
    def load(cls, path, net):
        z = np.load(path)
        h = cls(net, **json.loads(str(z["settings"])))
        for k in ["keys", "key_sum", "key_cnt", "seg_sum", "seg_cnt", "class_speed"]:
            setattr(h, k, z[k])
        h.fixed_speed = float(z["fixed_speed"])
        return h


def tune(net, train: Traversals, valid: Traversals, log=print):
    """Grid search of day grouping x interval x min_count on validation MAE (seconds per segment)."""
    results = []
    for day_mode in config.HIST_DAY_MODES:
        for interval in config.HIST_INTERVALS_MIN:
            h = HistoricalLookup(net, day_mode, interval).fit(train)
            for mc in config.HIST_MIN_COUNTS:
                h.min_count = mc
                pred, level, _, _ = h.lookup(valid.segment, valid.entry_ts)
                mae = float(np.mean(np.abs(pred - valid.duration)))
                results.append({"day_mode": day_mode, "interval_min": interval, "min_count": mc,
                                "valid_MAE_s": mae, "share_level0": float(np.mean(level == 0))})
                log(f"  hist {day_mode:8s} {interval:4d} min  min_count {mc:2d}: MAE {mae:6.2f} s, "
                    f"{100 * results[-1]['share_level0']:.0f}% from segment+time group")
    best = min(results, key=lambda r: r["valid_MAE_s"])
    return best, results
