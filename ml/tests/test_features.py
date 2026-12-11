"""Segment features (report 6.3.2) and standardisation (6.3.4)."""
import numpy as np
import pytest

import config
from conftest import MONDAY_8
from features import BINARY, FEATURE_NAMES, NUMERIC, SegmentFeatures
from historical import HistoricalLookup
from preparation import Traversals

T = MONDAY_8


@pytest.fixture
def feats(net):
    trav = Traversals(np.array([0, 0, 1, 1, 2, 3]), np.full(6, T), np.array([10., 12., 20., 22., 30., 5.]))
    f = SegmentFeatures(HistoricalLookup(net, "weekpart", 60, 2).fit(trav))
    X_raw, _ = f.raw(trav.segment, trav.entry_ts)
    return f.fit_scaler(X_raw)


def test_feature_matrix_has_the_documented_columns(feats):
    X, hist = feats.build([0, 1, 2, 3, 4, 5], np.full(6, T))
    assert X.shape == (6, len(FEATURE_NAMES)) == (6, len(NUMERIC) + len(BINARY))
    assert np.isfinite(X).all()
    assert len(hist) == 6


def test_each_one_hot_group_has_exactly_one_active_column(feats):
    X_raw, _ = feats.raw([0, 1, 2, 3, 4, 5], np.full(6, T))
    for prefix in ("road_", "dow_", "fallback_level_"):
        cols = [i for i, n in enumerate(FEATURE_NAMES) if n.startswith(prefix)]
        assert (X_raw[:, cols].sum(axis=1) == 1).all(), prefix


def test_road_type_and_weekday_are_encoded(feats):
    X_raw, _ = feats.raw([3], [T])
    assert X_raw[0, FEATURE_NAMES.index("road_motorway")] == 1
    assert X_raw[0, FEATURE_NAMES.index("dow_mon")] == 1


def test_unfamiliar_road_type_maps_to_unknown(feats):
    X_raw, _ = feats.raw([5], [T])
    assert X_raw[0, FEATURE_NAMES.index("road_unknown")] == 1


def test_missing_speed_limit_is_imputed_and_flagged(feats):
    X_raw, _ = feats.raw([0, 1], [T, T])
    flag = FEATURE_NAMES.index("maxspeed_missing")
    assert X_raw[:, flag].tolist() == [0, 1]                 # fid 0 has 50 km/h, fid 1 has none
    X = feats.transform(X_raw)
    assert np.isfinite(X[:, FEATURE_NAMES.index("maxspeed_kmh")]).all()


def test_time_of_day_is_cyclic(feats):
    just_before, just_after = T - 8 * 3600 - 60, T - 8 * 3600 + 60      # 23:59 and 00:01
    X_raw, _ = feats.raw([1, 1], [just_before, just_after])
    s, c = FEATURE_NAMES.index("tod_sin"), FEATURE_NAMES.index("tod_cos")
    assert abs(X_raw[0, s] - X_raw[1, s]) < 0.01 and abs(X_raw[0, c] - X_raw[1, c]) < 0.01


def test_numeric_features_are_standardised_with_training_statistics(net):
    rng = np.random.default_rng(0)
    seg = rng.integers(0, 4, 500)
    trav = Traversals(seg, T + rng.uniform(0, 86400, 500), rng.uniform(5, 50, 500))
    f = SegmentFeatures(HistoricalLookup(net, "weekpart", 60, 2).fit(trav))
    X_raw, _ = f.raw(trav.segment, trav.entry_ts)
    X = f.fit_scaler(X_raw).transform(X_raw)
    k = len(NUMERIC)
    varying = X_raw[:, :k].std(axis=0) > 0
    np.testing.assert_allclose(X[:, :k].mean(axis=0), 0, atol=1e-4)
    np.testing.assert_allclose(X[:, :k].std(axis=0)[varying], 1, atol=1e-3)


def test_stored_settings_reproduce_the_same_features(feats):
    copy = SegmentFeatures.from_json(feats.to_json(), feats.hist)
    a, _ = feats.build([0, 2, 5], [T, T, T])
    b, _ = copy.build([0, 2, 5], [T, T, T])
    np.testing.assert_array_equal(a, b)


def test_feature_order_mismatch_is_refused(feats):
    stored = feats.to_json()
    stored["feature_names"] = list(reversed(stored["feature_names"]))
    with pytest.raises(ValueError):
        SegmentFeatures.from_json(stored, feats.hist)
