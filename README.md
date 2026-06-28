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
  NotificationService/ SignalR i HTTP servis za alarm notifikacije
  MonitoringClient/    Konzolni klijent za pracenje SignalR alarma

docker/                docker-compose i lokalna infrastruktura
k8s/                   Kubernetes/Minikube manifesti
docs/                  Arhitektura, bezbednost, konsenzus i screenshots
```

## Implementirane funkcionalnosti

- Simulacija senzora kroz `SensorClient`, ukljucujuci standardni i malicious demo scenario.
- Alarm prioriteti na ocitavanjima i prosledjivanje alarma ka notifikacionom servisu.
- `IngestionService` API za prijem sigurnih ocitavanja, pregled stanja senzora i report endpoint-e.
- PostgreSQL perzistencija za ocitavanja, stanja senzora, konsenzus vrednosti, anomalije i alarm dogadjaje.
- Fault tolerance kroz pracenje aktivnih/neaktivnih senzora i privremeno blokiranje poznatih senzora.
- Sigurna komunikacija: AES enkripcija payload-a i RSA digitalni potpis poruke.
- Replay zastita kroz proveru starosti poruke, buduceg vremenskog odstupanja i rastuceg `MessageId`.
- DoS/rate limiting zastita sa privremenim blokiranjem senzora koji salje previse zahteva.
- `ConsensusService` sa pojednostavljenim BFT pristupom kroz trimmed mean nad dobrim senzorima.
- Detekcija malicioznog senzora i trajno cuvanje `BAD` statusa u stanju senzora.
- Perzistencija `AlarmEvents` za alarmna ocitavanja i istorijski pregled alarma.
- SignalR notifikacije kroz `NotificationService` i konzolni `MonitoringClient`.
- Docker Compose setup sa PostgreSQL healthcheck-om i backend servisima.
- Kubernetes/Minikube manifesti za deployment lokalno izgradjenih image-a.
- Dokumentacija arhitekture, bezbednosti, konsenzusa, demo pokretanja i screenshot checklist-a.

## Lokalno pokretanje za razvoj

Preduslovi:

- .NET SDK
- Docker Desktop

Za kompletan demo preporucen je postupak iz sekcije "Pokretanje za odbranu". Ako servise pokreces lokalno kroz `dotnet run`, prvo pokreni samo PostgreSQL iz Docker Compose konfiguracije:

```bash
docker compose -f docker/docker-compose.yml up -d postgres
```

`docker-compose` konfiguracija ima PostgreSQL healthcheck (`pg_isready`). Kada se pokrece kompletan Docker Compose backend, `IngestionService` i `ConsensusService` cekaju da baza bude spremna prije pokretanja.

Pokretanje `NotificationService` lokalno:

```bash
dotnet run --project src/NotificationService/NotificationService.csproj --launch-profile http
```

Pokretanje `IngestionService` lokalno:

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

Pokretanje `ConsensusService` lokalno nakon baze i `IngestionService`:

```bash
dotnet run --project src/ConsensusService/ConsensusService.csproj
```

Servis periodično racuna BFT konsenzus iz sacuvanih ocitavanja i azurira stanje detekcije anomalija.

## Pokretanje za odbranu

Ovaj setup pokrece backend servise kroz Docker Compose, a `SensorClient` i `MonitoringClient` lokalno kroz .NET CLI. Pre pokretanja proveriti da je instaliran .NET SDK, Docker Desktop i `openssl`.

### Lokalni secrets fajlovi

Kriptografski fajlovi nisu commit-ovani u repozitorijum. Direktorijum `secrets/` je namerno ignorisan kroz Git i mora se napraviti lokalno:

```bash
mkdir -p secrets

openssl rand -base64 32 > secrets/aes-key.txt

openssl genrsa -out secrets/sensor-private-key.pem 2048

openssl rsa -in secrets/sensor-private-key.pem \
  -pubout \
  -out secrets/sensor-public-key.pem
```

Namena fajlova:

- `secrets/aes-key.txt` koristi `SensorClient` za enkripciju payload-a i `IngestionService` za dekripciju.
- `secrets/sensor-private-key.pem` koristi `SensorClient` za digitalni potpis poruka.
- `secrets/sensor-public-key.pem` koristi `IngestionService` za proveru potpisa.

U lokalnom .NET pokretanju putanje su definisane u `src/SensorClient/appsettings.Development.json` i `src/IngestionService/appsettings.Development.json`. U Docker Compose okruzenju `IngestionService` montira `secrets/aes-key.txt` i `secrets/sensor-public-key.pem` kao read-only fajlove u kontejner.

### Docker Compose backend

Za cist demo moze se obrisati prethodni volumen baze i ponovo pokrenuti kompletan backend:

```bash
docker compose -f docker/docker-compose.yml down -v
docker compose -f docker/docker-compose.yml up -d
docker ps
```

Ocekivani kontejneri:

- `snus-sensor-postgres`
- `snus-ingestion-service`
- `snus-consensus-service`
- `snus-notification-service`

`IngestionService` je dostupan na `http://localhost:5095`, a `NotificationService` na `http://localhost:5100`.

### Lokalni klijenti

Monitoring klijent se povezuje na SignalR hub i prikazuje alarm notifikacije:

```bash
dotnet run --project src/MonitoringClient/MonitoringClient.csproj
```

Standardni senzor klijent salje enkriptovana i potpisana ocitavanja:

```bash
dotnet run --project src/SensorClient/SensorClient.csproj
```

Maliciozni demo salje odstupanja za scenario detekcije loseg senzora:

```bash
dotnet run --project src/SensorClient/SensorClient.csproj -- --malicious-demo --malicious-offset 60
```

### API provere

```bash
BASE_URL=http://localhost:5095

curl "$BASE_URL/api/sensors"
curl "$BASE_URL/api/sensors/active"
curl "$BASE_URL/api/readings/history?maxResults=10"
curl "$BASE_URL/api/consensus/latest"
curl "$BASE_URL/api/consensus/history?maxResults=10"
curl "$BASE_URL/api/alarms/history?maxResults=10"
```

Po potrebi se poznat senzor moze privremeno blokirati:

```bash
curl -X POST "$BASE_URL/api/sensors/sensor-001/block"
```

### SQL provere

```bash
docker compose -f docker/docker-compose.yml exec -T postgres psql -U snus -d snus_sensor_monitoring -c 'SELECT count(*) FROM "SensorReadings";'

docker compose -f docker/docker-compose.yml exec -T postgres psql -U snus -d snus_sensor_monitoring -c 'SELECT * FROM "ConsensusReadings" ORDER BY "CreatedAt" DESC LIMIT 5;'

docker compose -f docker/docker-compose.yml exec -T postgres psql -U snus -d snus_sensor_monitoring -c 'SELECT * FROM "AlarmEvents" ORDER BY "CreatedAt" DESC LIMIT 5;'
```

### Demo scenario za odbranu

1. Pokrenuti Docker Compose backend.
2. Pokrenuti `MonitoringClient`.
3. Pokrenuti standardni `SensorClient`.
4. Prikazati ocitavanja kroz bazu ili `GET /api/readings/history?maxResults=10`.
5. Prikazati alarm notifikaciju kroz `NotificationService` i `MonitoringClient`.
6. Pokrenuti malicious demo.
7. Sacekati da `ConsensusService` oznaci `sensor-005` kao `Bad`.
8. Prikazati `GET /api/consensus/latest`.
9. Prikazati `GET /api/alarms/history?maxResults=10`.
10. Prikazati `GET /api/sensors` i proveriti da `sensor-005` ima los kvalitet.
11. Po zelji demonstrirati `POST /api/sensors/{sensorId}/block`.

### Screenshotovi

Checklist za screenshotove nalazi se u [docs/screenshots/README.md](docs/screenshots/README.md). To je samo lista za pripremu; realne screenshotove treba dodati rucno pre finalne predaje iz stvarno pokrenutog sistema.

## Kubernetes / Minikube

Kubernetes manifesti su u `k8s/` i pripremljeni su za Minikube demo. Prave kriptografske vrednosti nisu commit-ovane u repozitorijum, pa se secrets fajlovi moraju generisati lokalno pre deployment-a. Ako Kubernetes demo nije prethodno testiran u lokalnom okruzenju, treba ga proveriti u Minikube-u pre odbrane.

Manifesti za aplikacione servise koriste lokalne image-e:

```text
snus-ingestion-service:latest
snus-consensus-service:latest
snus-notification-service:latest
```

Postavljen je `imagePullPolicy: Never`, sto znaci da Kubernetes ne povlaci image-e iz registry-ja. Image-e treba izgraditi unutar Minikube Docker daemon-a:

```bash
eval $(minikube docker-env)

docker build -t snus-ingestion-service:latest -f docker/IngestionService.Dockerfile .
docker build -t snus-consensus-service:latest -f docker/ConsensusService.Dockerfile .
docker build -t snus-notification-service:latest -f docker/NotificationService.Dockerfile .
```

`IngestionService` ocekuje Kubernetes Secret `snus-crypto-secrets` sa fajlovima:

```text
aes-key.txt
sensor-public-key.pem
```

Primer strukture je u `k8s/secrets.example.yaml`, ali taj fajl sadrzi samo placeholder vrednosti i ne treba ga koristiti kao realan secret. Pravi Secret kreirati iz lokalnih fajlova:

```bash
kubectl create secret generic snus-crypto-secrets \
  --from-file=aes-key.txt=secrets/aes-key.txt \
  --from-file=sensor-public-key.pem=secrets/sensor-public-key.pem
```

Zatim primeniti manifeste redom:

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

`POST /api/readings` prima siguran zahtev sa AES-enkriptovanim payload-om i RSA potpisom, validira ga, upisuje u bazu i azurira stanje senzora. U normalnom radu takve zahteve generise `SensorClient`.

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
