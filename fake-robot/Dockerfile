FROM python:3.12-slim-bookworm@sha256:632b142d1919e68b62ff253ce73cec78dc0ea7ae7809f096f50e36311ac3d0b2

WORKDIR /app
COPY contract/requirements.txt .
RUN pip install --no-cache-dir --root-user-action=ignore -r requirements.txt

COPY contract/contract.py fake-robot/replay.py fake-robot/record.py ./
COPY contract/schemas schemas

ENV PYTHONUNBUFFERED=1
CMD ["sh", "-c", "exec python replay.py \"$FIXTURE\""]
