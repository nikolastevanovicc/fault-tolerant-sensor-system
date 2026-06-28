# SNUS Sensor Monitoring

Distribuirani sistem za prikupljanje, obradu i cuvanje podataka sa senzora temperature.

## Struktura

```text
src/
  Shared/              DTO modeli, enum-i i ugovori koje dele svi servisi
  Persistence/         EF Core DbContext, entiteti i migracije
  SensorClient/        Konzolna aplikacija koja simulira senzore
  IngestionService/    ASP.NET Core Web API za prijem ocitavanja
  ConsensusService/    Worker servis za BFT konsenzus i detekciju anomalija

docker/                docker-compose i lokalna infrastruktura
k8s/                   Kubernetes/Minikube manifesti
docs/                  Arhitektura, bezbednost, konsenzus i screenshots
```

## Trenutni fokus

Prvi deo projekta radi Student 1:

- solution i struktura repozitorijuma
- Shared modeli i enum-i
- SensorClient za najmanje 5 senzora
- IngestionService endpoint `POST /api/readings`
- PostgreSQL upis ocitavanja i stanja senzora
- alarmi, blokiranje i osnovna detekcija neaktivnih senzora

## Pokretanje

Preduslovi:

- .NET SDK
- Docker Desktop

Pokretanje PostgreSQL baze:

```bash
docker compose -f docker/docker-compose.yml up -d
```

`docker-compose` konfiguracija ima PostgreSQL healthcheck (`pg_isready`). `IngestionService` i `ConsensusService` cekaju da baza bude spremna prije pokretanja, kako EF migracije i konsenzus worker ne bi krenuli dok PostgreSQL jos odbija konekcije.

Pokretanje servera:

```bash
dotnet run --project src/IngestionService/IngestionService.csproj --launch-profile http
```

Server koristi adresu:

```text
http://localhost:5095
```

Pokretanje klijenta sa 5 simuliranih senzora:

```bash
dotnet run --project src/SensorClient/SensorClient.csproj
```

Pokretanje klijenta sa malicioznim senzorom:

```bash
dotnet run --project src/SensorClient/SensorClient.csproj -- --malicious-demo --malicious-offset 60
```

Zaustavljanje klijenta:

```text
Ctrl+C
```

## Pokretanje ConsensusService

Nakon pokretanja baze i `IngestionService`, pokrenuti worker servis:

```bash
dotnet run --project src/ConsensusService/ConsensusService.csproj
```

Servis periodično racuna BFT konsenzus iz sacuvanih ocitavanja i azurira stanje detekcije anomalija.

## Kubernetes / Minikube

Kubernetes manifesti su u `k8s/`. Prave kriptografske vrednosti nisu commit-ovane u repozitorijum. `IngestionService` ocekuje Kubernetes Secret `snus-crypto-secrets` sa fajlovima:

```text
aes-key.txt
sensor-public-key.pem
```

Primer strukture je u `k8s/secrets.example.yaml`, ali taj fajl sadrzi samo placeholder vrednosti. Pravi Secret kreirati iz lokalnih fajlova:

```bash
kubectl create secret generic snus-crypto-secrets \
  --from-file=aes-key.txt=secrets/aes-key.txt \
  --from-file=sensor-public-key.pem=secrets/sensor-public-key.pem
```

Zatim primeniti manifeste:

```bash
kubectl apply -f k8s/postgres.yaml
kubectl apply -f k8s/notification.yaml
kubectl apply -f k8s/ingestion.yaml
kubectl apply -f k8s/consensus.yaml
kubectl apply -f k8s/ingress.yaml
```

Ingress rutira `IngestionService` API rute `/api/readings`, `/api/sensors`, `/api/consensus` i `/api/alarms`, a `NotificationService` rute `/api/notifications` i `/alarmHub`.

## API rute

```text
GET  /health
POST /api/readings
GET  /api/readings/history
GET  /api/alarms/history
GET  /api/consensus/latest
GET  /api/consensus/history
GET  /api/sensors
GET  /api/sensors/active
POST /api/sensors/{sensorId}/block
```

`POST /api/readings` prima jedno ocitavanje senzora, validira ga, upisuje u bazu i azurira stanje senzora.

`GET /api/alarms/history` vraca historiju alarm dogadjaja koji su sacuvani pri prijemu ocitavanja sa prioritetom alarma 1, 2 ili 3.

`GET /api/sensors` vraca sve poznate senzore. Senzor je aktivan ako je server primio njegovu poruku u poslednjih 10 sekundi.

`POST /api/sensors/{sensorId}/block` blokira poznat senzor na 30 sekundi. Blokada se cuva u `SensorStates.BlockedUntil`, pa ostaje vidljiva kroz API i posle restarta `IngestionService`. Dok je blokiran, server odbija njegova ocitavanja sa `423 Locked`.

Rider HTTP request primeri nalaze se u `src/IngestionService/IngestionService.http` i `src/NotificationService/NotificationService.http`.

## Baza

Podrazumevani connection string:

```text
Host=localhost;Port=5432;Database=snus_sensor_monitoring;Username=snus;Password=snus
```

Tabele koje se trenutno koriste:

```text
SensorReadings
SensorStates
AlarmEvents
ConsensusReadings
SensorAnomalyStates
```

Alarmi se prosljedjuju ka `NotificationService`, ali se istovremeno evidentiraju u tabeli `AlarmEvents`.

Servis pri pokretanju primenjuje Entity Framework Core migracije.

Provera podataka u bazi:

```bash
docker compose -f docker/docker-compose.yml exec -T postgres psql -U snus -d snus_sensor_monitoring -c 'select count(*) from "SensorReadings";'
```

Provera poslednjih alarm dogadjaja:

```bash
BASE_URL=http://localhost:5095
curl "$BASE_URL/api/alarms/history?maxResults=10"
```

## Dokumentacija

Pregled komponenti, toka podataka, API ruta i deployment arhitekture nalazi se u [docs/architecture.md](docs/architecture.md).

Detalji BFT algoritma, detekcije malicioznih senzora, demo scenarija i report endpoint-a nalaze se u [docs/consensus.md](docs/consensus.md).

Bezbednosne mere za šifrovanje, digitalni potpis, replay zaštitu i rate limiting opisane su u [docs/security.md](docs/security.md).

## Demo scenario

1. Pokrenuti PostgreSQL.
2. Pokrenuti `IngestionService`.
3. Pokrenuti `SensorClient`.
4. Proveriti da server prima `HTTP 200` odgovore za senzore.
5. Otvoriti `GET /api/sensors` i proveriti da postoji 5 senzora.
6. Blokirati senzor preko `POST /api/sensors/sensor-001/block`.
7. Proveriti da blokirani senzor privremeno dobija `423 Locked`.
