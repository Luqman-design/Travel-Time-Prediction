"""Seed only the disposable test DB and write a real, tiny production-format Model Store."""
import json
from datetime import datetime, timezone
from pathlib import Path

import joblib
import numpy as np
import psycopg
from psycopg.types.json import Jsonb
from sklearn.tree import DecisionTreeRegressor

import config
from data_access import RoadNetwork
from features import SegmentFeatures
from historical import HistoricalLookup
from preparation import Traversals

fixture = json.loads(Path("/tests/fixtures/network.json").read_text())
edges = fixture["edges"]
# This service has no production connection settings or host database access.
with psycopg.connect("host=db dbname=ttp_test user=ttp_test password=ttp_test") as conn:
    conn.execute("CREATE EXTENSION IF NOT EXISTS postgis")
    conn.execute("CREATE TABLE osm_nodes (osmid bigint PRIMARY KEY)")
    conn.execute("""CREATE TABLE osm_edges (
        fid bigint PRIMARY KEY, u bigint, v bigint, length double precision,
        name text, highway text, geometry geometry(LineString, 4326))""")
    conn.execute("CREATE TABLE trajectories (dataset text, road_points jsonb)")
    for node in fixture["nodes"]:
        conn.execute("INSERT INTO osm_nodes VALUES (%s)", (node,))
    for edge in edges:
        geometry = json.dumps({"type": "LineString", "coordinates": edge["coordinates"]})
        conn.execute("""INSERT INTO osm_edges VALUES
            (%s, %s, %s, %s, %s, 'residential', ST_SetSRID(ST_GeomFromGeoJSON(%s), 4326))""",
            (edge["id"], edge["u"], edge["v"], edge["length"], edge["name"], geometry))
        seconds = edge["static_seconds"]
        if seconds is not None:
            # Two observations make the known arithmetic mean, not a single lucky value.
            points = [[edge["id"], 1000, 5, seconds - 10], [edge["id"], 2000, 5, seconds + 10]]
            conn.execute("INSERT INTO trajectories VALUES ('traj_train_100', %s)", (Jsonb(points),))
    # These must not influence the loaded static weights.
    conn.execute("INSERT INTO trajectories VALUES ('traj_valid', '[[0,1000,5,9999]]')")

model_dir = Path(config.MODEL_STORE) / "synthetic-v1"
model_dir.mkdir(parents=True, exist_ok=True)
net = RoadNetwork(
    edge_u=np.array([e["u"] for e in edges]), edge_v=np.array([e["v"] for e in edges]),
    length=np.array([e["length"] for e in edges], dtype=float),
    road_class=np.full(len(edges), config.HIGHWAY_CLASSES.index("residential"), dtype=np.int8),
    maxspeed=np.full(len(edges), 36, dtype=np.float32))
net.save(model_dir / "network.npz")

# Every weekday at 08:xx and 17:xx has distinct segment durations. The learned tree
# uses the real feature builder, historical lookup and sequential route prediction.
ids, times, durations = [], [], []
for hour, multiplier in [(8, 1), (17, 2)]:
    ts = datetime(2026, 12, 1, hour, 15, tzinfo=timezone.utc).timestamp()
    for edge in edges:
        ids.append(edge["id"])
        times.append(ts)
        durations.append(edge["morning_seconds"] * multiplier)
trav = Traversals(np.array(ids), np.array(times), np.array(durations, dtype=float))
hist = HistoricalLookup(net, day_mode="weekpart", interval_min=60, min_count=1).fit(trav)
hist.save(model_dir / "historical.npz")
features = SegmentFeatures(hist)
raw, _ = features.raw(trav.segment, trav.entry_ts)
features.fit_scaler(raw)
estimator = DecisionTreeRegressor(random_state=42).fit(features.transform(raw), trav.duration)
(model_dir / "features.json").write_text(json.dumps(features.to_json()))
joblib.dump({"name": fixture["model"], "estimator": estimator}, model_dir / "model.joblib")
(Path(config.MODEL_STORE) / "LATEST").write_text(model_dir.name)
print("Seeded synthetic PostGIS network and deterministic Model Store", flush=True)
