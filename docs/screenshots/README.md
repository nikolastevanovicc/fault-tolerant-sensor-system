# Checklist screenshotova

Ovaj direktorijum je za realne screenshotove sistema pre finalne predaje. Screenshotove treba napraviti rucno iz stvarno pokrenutog sistema; ne dodavati lazne ili generisane slike koje ne prikazuju stvarno stanje aplikacije.

Preporuceni fajlovi:

- `docker-compose-running.png` - pokrenuti Docker Compose kontejneri.
- `sensor-client-readings.png` - `SensorClient` koji salje enkriptovana i potpisana ocitavanja.
- `monitoring-client-signalr-alarm.png` - `MonitoringClient` koji prima alarm preko SignalR-a.
- `consensus-service-bad-sensor.png` - log ili prikaz da je `ConsensusService` detektovao los senzor.
- `api-consensus-latest.png` - odgovor za `GET /api/consensus/latest`.
- `api-alarms-history.png` - odgovor za `GET /api/alarms/history?maxResults=10`.
- `database-consensus-readings.png` - SQL prikaz poslednjih zapisa iz `ConsensusReadings`.
- `database-alarm-events.png` - SQL prikaz poslednjih zapisa iz `AlarmEvents`.
- `kubernetes-minikube-resources.png` - Minikube resursi, samo ako se Kubernetes demonstrira.

Checklist pre predaje:

- [ ] Screenshotovi su napravljeni iz stvarno pokrenutog sistema.
- [ ] Na screenshotovima se vide relevantne komande, endpointi ili nazivi servisa.
- [ ] Nema privatnih kljuceva, tajni ili vrednosti iz `secrets/` direktorijuma.
- [ ] Kubernetes screenshot je dodat samo ako je Minikube deployment stvarno testiran.
