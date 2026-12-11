"""The neural network's training loop (report 6.4, 6.5)."""
import numpy as np

import models as M


def data(n, seed):
    rng = np.random.default_rng(seed)
    X = rng.normal(size=(n, 3)).astype(np.float32)
    y = 30 + 10 * X[:, 0] + 5 * np.abs(X[:, 1]) + rng.normal(scale=1, size=n)
    return X, y


def test_network_learns_better_than_predicting_the_mean():
    X, y = data(4000, 0)
    Xv, yv = data(1000, 1)
    m = M.MLPWithValidation(hidden=16, learning_rate=0.01, max_epochs=15, patience=3).fit(X, y, Xv, yv)
    mse_model = np.mean((m.predict(Xv) - yv) ** 2)
    mse_mean = np.mean((y.mean() - yv) ** 2)
    assert mse_model < 0.2 * mse_mean


def test_early_stopping_keeps_the_best_epoch():
    X, y = data(2000, 2)
    Xv, yv = data(500, 3)
    m = M.MLPWithValidation(hidden=8, learning_rate=0.01, max_epochs=10, patience=2).fit(X, y, Xv, yv)
    best = min(h["valid_mse"] for h in m.history)
    assert m.history[m.best_epoch - 1]["valid_mse"] == best
    np.testing.assert_allclose(np.mean((m.predict(Xv) - yv) ** 2), best, rtol=1e-5)
    assert len(m.history) <= 10
