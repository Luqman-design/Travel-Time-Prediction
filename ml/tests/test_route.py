"""Route prediction with moving entry times (report 6.6.2) and the fallback rule (6.4)."""
import numpy as np

import models as M
from conftest import MONDAY_8
from features import SegmentFeatures
from historical import HistoricalLookup
from preparation import Traversals
from route import predict_routes

T = MONDAY_8


class Recorder:
    """Stub segment predictor: every segment takes `seconds`; remembers the entry times it saw."""

    def __init__(self, seconds=100.0):
        self.seconds, self.calls = seconds, []

    def predict_segments(self, seg, ts):
        self.calls.append((list(seg), list(ts)))
        return np.full(len(seg), self.seconds), np.zeros(len(seg), dtype=bool)


def test_total_is_the_sum_of_driven_parts():
    total, rate = predict_routes(Recorder(100), [0, 3], [0, 1, 2], [0.5, 1.0, 0.25], [T])
    np.testing.assert_allclose(total, [50 + 100 + 25])
    assert rate == 0


def test_each_segment_is_entered_when_the_previous_one_ends():
    rec = Recorder(100)
    predict_routes(rec, [0, 3], [0, 1, 2], [0.5, 1.0, 1.0], [T])
    entry_times = [ts[0] for _, ts in rec.calls]
    assert entry_times == [T, T + 50, T + 150]               # tau_{i+1} = tau_i + t_i


def test_several_routes_of_different_length_are_predicted_together():
    total, _, per_segment = predict_routes(Recorder(10), [0, 1, 4], [0, 1, 2, 3], [1, 1, 1, 1],
                                           [T, T], return_segments=True)
    np.testing.assert_allclose(total, [10, 30])
    np.testing.assert_allclose(per_segment, [10, 10, 10, 10])


def test_empty_route_list():
    total, rate = predict_routes(Recorder(), [0], [], [], [])
    assert len(total) == 0 and rate == 0


class Negative:
    def predict(self, X):
        return -np.ones(len(X))


def test_non_positive_predictions_are_replaced_by_the_historical_value(net):
    trav = Traversals(np.array([1, 1]), np.array([T, T]), np.array([20.0, 30.0]))
    feats = SegmentFeatures(HistoricalLookup(net, "weekpart", 60, 2).fit(trav))
    X_raw, _ = feats.raw(trav.segment, trav.entry_ts)
    feats.fit_scaler(X_raw)
    predictor = M.LearnedPredictor("broken", feats, Negative())
    d, replaced = predictor.predict_segments(np.array([1]), np.array([T]))
    assert replaced.tolist() == [True]
    assert d.tolist() == [25.0]                              # the historical mean
    total, rate = predict_routes(predictor, [0, 1], [1], [1.0], [T])
    assert total.tolist() == [25.0] and rate == 1.0
