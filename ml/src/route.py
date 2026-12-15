"""
Route prediction (report 6.6.2).

The first segment is entered at the departure time; each later entry time is the previous
entry time plus the predicted (driven part of the) duration:

    tau_1 = tau_0,   t_i = f(x(e_i, tau_i)) * driven_fraction_i,   tau_{i+1} = tau_i + t_i
    total = sum_i t_i

The route itself stays fixed. Many routes are predicted together: step k handles the k-th
segment of every route that is long enough.
"""
from __future__ import annotations

import numpy as np


def predict_routes(predictor, route_bounds, segment_ids, fractions, departure_times, return_segments=False):
    """
    route_bounds: route r consists of the positions route_bounds[r] .. route_bounds[r + 1] - 1
    in segment_ids and fractions, so it has one more entry than there are routes.
    """
    route_bounds = np.asarray(route_bounds, dtype=np.int64)
    segment_ids = np.asarray(segment_ids, dtype=np.int64)
    fractions = np.asarray(fractions, dtype=np.float64)
    route_lengths = np.diff(route_bounds)
    entry_times = np.asarray(departure_times, dtype=np.float64).copy()
    totals = np.zeros(len(route_lengths))
    segment_times = np.zeros(len(segment_ids))
    fallbacks = 0
    longest_route = int(route_lengths.max()) if len(route_lengths) else 0
    for step in range(longest_route):
        routes = np.nonzero(route_lengths > step)[0]
        positions = route_bounds[routes] + step
        durations, replaced = predictor.predict_segments(segment_ids[positions], entry_times[routes])
        driven_times = durations * fractions[positions]
        segment_times[positions] = driven_times
        entry_times[routes] += driven_times
        totals[routes] += driven_times
        fallbacks += int(replaced.sum())
    fallback_rate = fallbacks / max(len(segment_ids), 1)
    return (totals, fallback_rate, segment_times) if return_segments else (totals, fallback_rate)
