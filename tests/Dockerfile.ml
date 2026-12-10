FROM python:3.12-slim
ENV PYTHONDONTWRITEBYTECODE=1 PYTHONUNBUFFERED=1 TTP_MODEL_STORE=/test-models PYTHONPATH=/app/ml/src
WORKDIR /app/ml/src
# Match the production dependency manifest; no test-only model loader or /predict code.
COPY ml/requirements.txt /tmp/requirements.txt
RUN pip install --no-cache-dir -r /tmp/requirements.txt
COPY ml/src .
COPY tests /tests
CMD ["uvicorn", "api:app", "--host", "0.0.0.0", "--port", "8001"]
