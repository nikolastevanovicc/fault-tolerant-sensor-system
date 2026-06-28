# Arhitektura sistema

## Cilj sistema

Sistem prikuplja temperaturna očitavanja sa simuliranih senzora, validira ih, čuva u PostgreSQL bazi, detektuje alarme, računa konsenzusne vrijednosti i prepoznaje senzore koji se ponašaju sumnjivo ili maliciozno. Kada se detektuje alarm, sistem šalje real-time notifikaciju ka monitoring klijentu preko SignalR-a.

Arhitektura je podijeljena na više .NET komponenti:

```text
src/
  SensorClient/        Konzolni simulator senzora
  IngestionService/    ASP.NET Core Web API za prijem očitavanja
  ConsensusService/    Worker servis za konsenzus i detekciju anomalija
  NotificationService/ ASP.NET Core servis za SignalR notifikacije
  MonitoringClient/    Konzolni SignalR klijent za alarme
  Persistence/         EF Core DbContext, entiteti i migracije
  Shared/              DTO modeli, enum-i i sigurnosni helperi
```

## Glavne komponente

### SensorClient

`SensorClient` je konzolna aplikacija koja simulira tačno 5 senzora:

- `sensor-001`,
- `sensor-002`,
- `sensor-003`,
- `sensor-004`,
- `sensor-005`.

Svaki senzor generiše temperaturno očitavanje na svakih 1-10 sekundi. Klijent za svako očitavanje računa `AlarmPriority` na osnovu pragova senzora, povećava `MessageId`, pravi bezbedan zahtjev, šifruje payload i potpisuje poruku prije slanja na `IngestionService`.

Podrazumijevana adresa servera je:

```text
http://localhost:5095
```

Klijent podržava demo režime:

- `--malicious-demo` mijenja temperaturu izabranog senzora za zadati offset,
- `--dos-demo` šalje burst poruka za izabrani senzor radi demonstracije rate limit-a.

### IngestionService

`IngestionService` je ASP.NET Core Web API koji prima senzorska očitavanja.

Njegove odgovornosti su:

- prijem `POST /api/readings` zahtjeva,
- validacija formata bezbedne poruke,
- RSA provjera digitalnog potpisa,
- AES dešifrovanje payload-a,
- provjera da se spoljašnji `SensorId` poklapa sa `SensorId` iz payload-a,
- replay zaštita preko `Timestamp` i `MessageId`,
- rate limiting po `SensorId`,
- privremeno blokiranje senzora,
- čuvanje očitavanja i stanja senzora u PostgreSQL,
- prosljeđivanje alarma ka `NotificationService`,
- izlaganje endpoint-a za historiju očitavanja, stanja senzora i konsenzus izvještaje.

Servis pri pokretanju registruje EF Core kontekst i `DatabaseInitializer`, koji primjenjuje migracije nad bazom.

### ConsensusService

`ConsensusService` je .NET Worker servis. Interval obrade se čita iz konfiguracije `Consensus:IntervalSeconds`, a trenutna vrijednost u `appsettings.json` je 60 sekundi.

Servis radi sledeće:

- periodično pokreće obradu,
- čita očitavanja iz prethodne potpuno završene UTC minute,
- ignoriše zapise gdje je `IsConsensusValue == true`,
- koristi samo očitavanja sa `Quality = Good`,
- dodatno isključuje senzore čiji je trenutni `SensorState.Quality = Bad`,
- grupiše očitavanja po `SensorId`,
- računa prosječnu temperaturu po senzoru za tu minutu,
- primjenjuje pojednostavljeni BFT trimmed mean algoritam,
- upisuje rezultat u `ConsensusReadings`,
- prati odstupanja senzora u `SensorAnomalyStates`,
- označava senzor kao `BAD` nakon više uzastopnih sumnjivih odstupanja.

Trenutne podrazumijevane vrijednosti za detekciju malicioznih senzora su:

```text
MaliciousDetection:DeviationThreshold = 10.0
MaliciousDetection:MaxConsecutiveDeviations = 3
```

### NotificationService

`NotificationService` je ASP.NET Core servis koji prima alarm notifikacije od `IngestionService`.

Implementirano je:

- `POST /api/notifications/alarm` za prijem alarma,
- SignalR hub na `/alarmHub`,
- slanje SignalR event-a `AlarmReceived` svim povezanim klijentima,
- `GET /health` za osnovnu provjeru dostupnosti.

Servis trenutno ne čuva alarme u bazu.

### MonitoringClient

`MonitoringClient` je konzolna aplikacija koja se povezuje na SignalR hub.

Podrazumijevana adresa huba je:

```text
http://localhost:5100/alarmHub
```

Klijent sluša `AlarmReceived` event i prikazuje podatke alarma u konzoli, uključujući `SensorId`, `MessageId`, temperaturu, prioritet i vremena mjerenja/prijema.

### Persistence

`Persistence` sadrži:

- `AppDbContext`,
- EF Core entitete,
- migracije,
- `DatabaseInitializer`.

Ovaj projekat koriste `IngestionService` i `ConsensusService`. `IngestionService` upisuje sirova očitavanja i stanje senzora, dok `ConsensusService` čita ta očitavanja i upisuje izvedene konsenzusne rezultate.

### Shared

`Shared` sadrži zajedničke tipove:

- DTO modele, npr. `SensorReadingDto`, `SecureSensorReadingRequestDto`, `SensorStateDto`, `AlarmNotificationDto`,
- enum-e `DataQuality` i `AlarmPriority`,
- sigurnosne helper klase `AesPayloadProtector` i `RsaPayloadSigner`.

## Tok podataka

Glavni tok podataka je:

1. `SensorClient` generiše temperaturno očitavanje.
2. `SensorClient` serijalizuje očitavanje, šifruje payload i potpisuje poruku.
3. `IngestionService` prima `SecureSensorReadingRequestDto`.
4. `IngestionService` provjerava potpis, dešifruje payload i radi replay/rate-limit validaciju.
5. `IngestionService` čuva prihvaćeno očitavanje i stanje senzora u PostgreSQL.
6. Ako očitavanje ima alarm, `IngestionService` evidentira alarm u `AlarmEvents` i šalje ga ka `NotificationService`.
7. `NotificationService` šalje alarm ka `MonitoringClient` preko SignalR-a.
8. `ConsensusService` periodično čita sačuvana očitavanja i računa konsenzus.
9. `ConsensusService` upisuje konsenzusne vrijednosti i ažurira kvalitet senzora ako detektuje maliciozno ponašanje.

```text
SensorClient
     |
     v
IngestionService -----> NotificationService -----> MonitoringClient
     |
     v
PostgreSQL <---------- ConsensusService
```

## Baza podataka

PostgreSQL je centralna baza podataka. Trenutno su implementirane sledeće tabele:

- `SensorReadings` - čuva prihvaćena senzorska očitavanja: `SensorId`, temperaturu, vrijeme mjerenja, vrijeme prijema, kvalitet, prioritet alarma, `MessageId` i oznaku `IsConsensusValue`.
- `SensorStates` - čuva trenutno stanje senzora: `LastMessageTime`, `IsActive`, `Quality`, `BlockedUntil` i `LastMessageId`.
- `AlarmEvents` - čuva alarm događaje za očitavanja sa prioritetom alarma 1, 2 ili 3, uključujući status pokušaja slanja notifikacije ka `NotificationService`.
- `ConsensusReadings` - čuva izvedene konsenzusne vrijednosti po minutu: period, vrijednost, broj korištenih senzora, broj sirovih očitavanja, algoritam i vrijeme kreiranja.
- `SensorAnomalyStates` - čuva stanje detekcije anomalija po senzoru: broj uzastopnih odstupanja, zadnje odstupanje i vrijeme ažuriranja.

## API rute

### IngestionService

Implementirane HTTP rute:

- `GET /health` - osnovna provjera dostupnosti servisa,
- `POST /api/readings` - prijem jednog bezbednog senzorskog očitavanja,
- `GET /api/readings/history` - historija očitavanja, sa filterima `sensorId`, `from`, `to`, `includeConsensus` i `maxResults`,
- `GET /api/alarms/history` - historija alarm događaja, sa filterima `sensorId`, `priority`, `from`, `to` i `maxResults`,
- `GET /api/sensors` - sva poznata stanja senzora,
- `GET /api/sensors/active` - senzori aktivni u poslednjih 10 sekundi,
- `POST /api/sensors/{sensorId}/block` - ručno blokiranje poznatog senzora na 30 sekundi,
- `GET /api/consensus/latest` - poslednja konsenzusna vrijednost,
- `GET /api/consensus/history` - historija konsenzusnih vrijednosti, sa filterima `from`, `to` i `maxResults`.

### NotificationService

Implementirane rute i hub:

- `GET /health` - osnovna provjera dostupnosti servisa,
- `POST /api/notifications/alarm` - prijem alarma od `IngestionService`,
- `/alarmHub` - SignalR hub za real-time alarm notifikacije.

### ConsensusService i MonitoringClient

`ConsensusService` je background worker i ne izlaže HTTP API. `MonitoringClient` je konzolni SignalR klijent i takođe ne izlaže HTTP API.

## Docker Compose arhitektura

`docker/docker-compose.yml` pokreće:

- `postgres`,
- `notification-service`,
- `ingestion-service`,
- `consensus-service`.

Mapirani portovi su:

- PostgreSQL: `5432:5432`,
- NotificationService: `5100:8080`,
- IngestionService: `5095:8080`.

`consensus-service` nema javno mapiran port jer radi kao worker.

`ingestion-service` koristi environment variable override vrijednosti:

```text
ConnectionStrings__DefaultConnection=Host=postgres;Port=5432;Database=snus_sensor_monitoring;Username=snus;Password=snus
NotificationService__BaseUrl=http://notification-service:8080
Security__AesKeyPath=/run/secrets/aes-key.txt
Security__SensorPublicKeyPath=/run/secrets/sensor-public-key.pem
```

Compose montira lokalne secret fajlove u `ingestion-service` container:

```text
../secrets/aes-key.txt:/run/secrets/aes-key.txt:ro
../secrets/sensor-public-key.pem:/run/secrets/sensor-public-key.pem:ro
```

Prije pokretanja kompletnog compose scenarija moraju postojati najmanje:

```text
secrets/aes-key.txt
secrets/sensor-public-key.pem
```

Za lokalno pokretanje `SensorClient` aplikacije potreban je i:

```text
secrets/sensor-private-key.pem
```

Napomena: `notification-service` u compose fajlu ima `depends_on: postgres`, ali trenutni kod `NotificationService` ne koristi bazu.

## Kubernetes / Minikube arhitektura

Kubernetes manifesti u `k8s/` definišu:

- `postgres` Deployment i ClusterIP Service,
- `ingestion-service` Deployment i ClusterIP Service,
- `notification-service` Deployment i ClusterIP Service,
- `consensus-service` Deployment,
- `snus-ingress` Ingress.

`ingestion-service` u Kubernetes-u koristi:

```text
ConnectionStrings__DefaultConnection=Host=postgres;Port=5432;Database=snus_sensor_monitoring;Username=snus;Password=snus
NotificationService__BaseUrl=http://notification-service:8080
Security__AesKeyPath=/app/secrets/aes-key.txt
Security__SensorPublicKeyPath=/app/secrets/sensor-public-key.pem
```

Kriptografski fajlovi se očekuju u Kubernetes Secret-u:

```text
snus-crypto-secrets
```

Secret mora sadržati ključeve `aes-key.txt` i `sensor-public-key.pem`, koji se montiraju kao fajlovi u `ingestion-service`. Realne vrijednosti se kreiraju lokalno i nisu commit-ovane u repozitorijum; `k8s/secrets.example.yaml` je samo template sa placeholder vrijednostima. Secret se montira u `ingestion-service` na:

```text
/app/secrets
```

Ingress koristi `nginx` ingress class i rutira:

- `/api/readings` prema `ingestion-service`,
- `/api/sensors` prema `ingestion-service`,
- `/api/consensus` prema `ingestion-service`,
- `/api/alarms` prema `ingestion-service`,
- `/api/notifications` prema `notification-service`,
- `/alarmHub` prema `notification-service`.

## Konfiguracija

Konfiguracija se čita iz `appsettings.json`, `appsettings.Development.json` i environment variable override vrijednosti.

Važne konfiguracije:

- `ConnectionStrings:DefaultConnection` - PostgreSQL connection string,
- `NotificationService:BaseUrl` - adresa `NotificationService` koju koristi `IngestionService`,
- `Security:AesKeyPath` - putanja do AES ključa,
- `Security:SensorPrivateKeyPath` - putanja do RSA privatnog ključa u `SensorClient`,
- `Security:SensorPublicKeyPath` - putanja do RSA javnog ključa u `IngestionService`,
- `Consensus:IntervalSeconds` - interval obrade `ConsensusService`,
- `MaliciousDetection:DeviationThreshold` - prag odstupanja od konsenzusa,
- `MaliciousDetection:MaxConsecutiveDeviations` - broj uzastopnih odstupanja prije označavanja senzora kao `BAD`.

U Docker Compose i Kubernetes okruženju koriste se .NET environment variable nazivi sa `__`, npr. `ConnectionStrings__DefaultConnection` i `Security__AesKeyPath`.

## Fault tolerance

Fault tolerance logika je implementirana kroz stanje senzora i konsenzus:

- neaktivnost senzora se određuje na osnovu `LastMessageTime`,
- prag za aktivnost je 10 sekundi,
- senzori mogu biti privremeno blokirani preko perzistiranog `SensorStates.BlockedUntil`,
- rate limit automatski blokira senzor na 30 sekundi,
- ručni endpoint `POST /api/sensors/{sensorId}/block` takođe blokira senzor na 30 sekundi,
- `ConsensusService` može označiti senzor kao `BAD`,
- budući konsenzus isključuje senzore sa `Quality = Bad`,
- `IngestionService` ne dozvoljava da novo dolazno `GOOD` očitavanje prepiše već sačuvano `BAD` stanje senzora.

Sistem detektuje neaktivne senzore, ali trenutno ne postoji automatski mehanizam zamjene neaktivnog senzora rezervnim senzorom.

## Konzistentnost

Sirova očitavanja se prvo validiraju i upisuju u `SensorReadings`. Istovremeno se ažurira `SensorStates`, uključujući `LastMessageId`, `LastMessageTime`, `Quality` i `BlockedUntil`.

`ConsensusService` zatim računa izvedenu konsenzusnu vrijednost za prethodnu potpunu UTC minutu i rezultat upisuje u `ConsensusReadings`.

Duplikati konsenzusnih zapisa se sprečavaju na dva nivoa:

- `ConsensusService` prije obrade provjerava da li već postoji zapis za isti `PeriodStart` i `PeriodEnd`,
- EF model definiše unique index nad kombinacijom `PeriodStart` i `PeriodEnd`.

## Bezbednost

Bezbednost komunikacije između `SensorClient` i `IngestionService` uključuje:

- AES šifrovanje payload-a,
- RSA digitalni potpis nad `{SensorId}.{Iv}.{EncryptedPayload}`,
- replay zaštitu preko `Timestamp` i `MessageId`,
- rate limiting po `SensorId`,
- privremeno blokiranje senzora.

Detalji su opisani u [docs/security.md](security.md).

## Konsenzus

Konsenzus je pojednostavljeni BFT trimmed mean:

- očitavanja se grupišu po senzoru,
- računa se prosjek po senzoru,
- za najmanje 5 senzora uklanja se najniža i najviša vrijednost,
- prosjek preostalih vrijednosti postaje konsenzus,
- senzori koji više puta odstupaju od konsenzusa mogu biti označeni kao `BAD`.

Detalji su opisani u [docs/consensus.md](consensus.md).

## Ograničenja arhitekture

Ograničenja trenutne implementacije:

- ovo je studentski/demo distribuirani sistem, a ne production-grade platforma,
- simulira se tačno 5 aktivnih senzora i ne postoji rezervni pool senzora,
- neaktivni senzori se detektuju, ali se ne zamjenjuju automatski,
- Kubernetes `snus-crypto-secrets` mora se kreirati ručno,
- svi simulirani senzori koriste zajednički demo RSA par ključeva,
- produkciona verzija bi trebalo da koristi poseban ključ po senzoru i mapu `SensorId -> public key`,
- API i SignalR hub trenutno nemaju pun authentication/authorization sloj,
- rate limiting je in-memory i per `SensorId`, bez distribuiranog brojača,
- Docker/Kubernetes konfiguracije koriste razvojne HTTP adrese bez konfigurisane TLS terminacije.

## Redosled pokretanja za lokalni demo

Pokretanje PostgreSQL baze:

```bash
docker compose -f docker/docker-compose.yml up -d postgres
```

Primjena migracija, ako se želi ručno pokretanje prije servisa:

```bash
dotnet ef database update \
  --project src/Persistence/Persistence.csproj \
  --startup-project src/IngestionService/IngestionService.csproj
```

`IngestionService` inače pri pokretanju koristi `DatabaseInitializer` i primjenjuje migracije automatski.

Pokretanje `IngestionService`:

```bash
dotnet run --project src/IngestionService/IngestionService.csproj --launch-profile http
```

Pokretanje `NotificationService`:

```bash
dotnet run --project src/NotificationService/NotificationService.csproj --launch-profile http
```

Pokretanje `MonitoringClient`:

```bash
dotnet run --project src/MonitoringClient/MonitoringClient.csproj
```

Pokretanje `SensorClient`:

```bash
dotnet run --project src/SensorClient/SensorClient.csproj
```

Pokretanje `ConsensusService`:

```bash
dotnet run --project src/ConsensusService/ConsensusService.csproj
```

Za kompletniji Docker Compose scenario:

```bash
docker compose -f docker/docker-compose.yml up --build
```

`SensorClient` i `MonitoringClient` nisu dio trenutnog `docker-compose.yml` fajla, pa se za demo pokreću odvojeno kao lokalne konzolne aplikacije.
