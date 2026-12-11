# Image for the ML component: training (train.py) and the prediction service (api.py).
# Built by the root docker-compose.yml; see ml/README.md, section "Docker".
FROM python:3.12-slim

ENV PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1 \
    TTP_MODEL_STORE=/app/ml/models

WORKDIR /app/ml
COPY requirements.txt .
RUN pip install --no-cache-dir -r requirements.txt

COPY src ./src
COPY tests ./tests
COPY pytest.ini .
WORKDIR /app/ml/src

# The Model Store (trained models + data cache) is mounted from the host at /app/ml/models,
# so trained models survive when containers are removed.
EXPOSE 8001
CMD ["uvicorn", "api:app", "--host", "0.0.0.0", "--port", "8001"]
