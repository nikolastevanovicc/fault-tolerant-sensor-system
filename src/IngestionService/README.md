# IngestionService

ASP.NET Core Web API servis za prijem, validaciju, dekripciju i cuvanje ocitavanja senzora.

## Baza

Servis koristi PostgreSQL preko Entity Framework Core-a.

Podrazumevani connection string:

```text
Host=localhost;Port=5432;Database=snus_sensor_monitoring;Username=snus;Password=snus
```

Lokalna PostgreSQL baza moze se pokrenuti iz repozitorijuma:

```bash
docker compose -f docker/docker-compose.yml up -d postgres
```

Pri pokretanju servis primenjuje Entity Framework Core migracije.

## Endpoint-i

- `GET /health` - osnovna provera dostupnosti servisa
- `POST /api/readings` - prijem sigurnog, enkriptovanog i potpisanog ocitavanja senzora
- `GET /api/readings/history` - historija senzorskih ocitavanja
- `GET /api/consensus/latest` - posljednja izracunata konsenzusna vrijednost
- `GET /api/consensus/history` - historija konsenzusnih vrijednosti
- `GET /api/alarms/history` - historija sacuvanih alarm dogadjaja
- `GET /api/sensors` - pregled svih poznatih senzora i njihovog trenutnog statusa
- `GET /api/sensors/active` - pregled trenutno aktivnih senzora
- `POST /api/sensors/{sensorId}/block` - privremeno blokira poznati senzor na 30 sekundi

Primer zahteva nalazi se u `IngestionService.http`.

`POST /api/readings` ocekuje `SecureSensorReadingRequestDto`. Payload je AES-enkriptovan,
a zahtev je potpisan RSA potpisom. Takve zahteve u normalnom radu generise `SensorClient`;
rucni plain JSON primeri sa `SensorReadingDto` vise nisu validni za ovaj endpoint.

`GET /api/sensors` i `GET /api/sensors/active` dinamicki racunaju aktivni status iz
`LastMessageTime`. Senzor se smatra aktivnim ako je server primio njegovu poruku u
poslednjih 10 sekundi.

Ako ocitavanje sadrzi alarm prioriteta veceg od 0, servis cuva `AlarmEvent` u bazi i
pokusa da prosledi alarm ka `NotificationService`.

Ako je senzor blokiran, server odbija njegovo ocitavanje dok ne prodje vreme iz `BlockedUntil`.

Ako `ConsensusService` oznaci senzor kao `BAD`, taj status se cuva u `SensorStates`.
Kasnije dolazne poruke sa `Quality = Good` ne mogu obrisati vec sacuvani `BAD` status.
