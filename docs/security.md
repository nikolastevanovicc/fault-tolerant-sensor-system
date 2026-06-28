# Bezbednosne mere

## Cilj

Cilj bezbednosnog dela sistema je da se zaštiti komunikacija između `SensorClient` aplikacije i `IngestionService` API-ja. Sistem smanjuje rizik da neko pošalje nečitljiv, izmenjen ili ponovljen senzorski podatak, i uvodi osnovnu zaštitu od senzora koji šalje veliki broj poruka u kratkom vremenu.

Ova implementacija štiti prijem senzorskih očitavanja kroz:

- šifrovanje payload-a koji sadrži očitavanje senzora,
- RSA digitalni potpis nad spoljnim delom bezbedne poruke,
- proveru `Timestamp` i `MessageId` vrednosti radi replay zaštite,
- privremeno blokiranje senzora koji pređe dozvoljenu brzinu slanja.

Ovo je studentska/demo implementacija i nije potpuna produkciona bezbednosna arhitektura.

## Format bezbedne poruke

`SensorClient` ne šalje običan `SensorReadingDto` direktno na `POST /api/readings`. Umesto toga šalje `SecureSensorReadingRequestDto` iz projekta `Shared`.

Trenutna polja DTO-a su:

- `SensorId` - identifikator senzora iz spoljne poruke,
- `EncryptedPayload` - Base64 tekst šifrovanog JSON payload-a,
- `Iv` - Base64 inicijalizacioni vektor za AES dešifrovanje,
- `Signature` - Base64 RSA digitalni potpis.

Šifrovani payload je serijalizovani `SensorReadingDto`. Taj unutrašnji DTO sadrži:

- `SensorId`,
- `Temperature`,
- `Timestamp`,
- `Quality`,
- `AlarmPriority`,
- `MessageId`.

`IngestionService` nakon dešifrovanja dodatno proverava da je `SensorId` u spoljašnjoj poruci isti kao `SensorId` unutar dešifrovanog payload-a.

## Šifrovanje payload-a

Šifrovanje je implementirano u `Shared.Security.AesPayloadProtector`.

Tok slanja je sledeći:

1. `SensorClient` napravi `SensorReadingDto`.
2. `SensorClient` serijalizuje `SensorReadingDto` u JSON.
3. JSON payload se šifruje pomoću `System.Security.Cryptography.Aes`.
4. Za svaku poruku se generiše novi IV pomoću `aes.GenerateIV()`.
5. `EncryptedPayload` i `Iv` se šalju u `SecureSensorReadingRequestDto`.
6. `IngestionService` učitava isti AES ključ, dešifruje payload i nastavlja validaciju.

Kod ne podešava eksplicitno AES mode ili padding, nego koristi podrazumevano ponašanje klase `Aes` u .NET runtime-u. Payload nije direktno čitljiv na mreži bez AES ključa, ali ova implementacija ne koristi poseban AEAD režim kao što je AES-GCM.

AES ključ se učitava iz konfiguracije:

- `SensorClient`: `Security:AesKeyPath`
- `IngestionService`: `Security:AesKeyPath`

U lokalnom razvojnom podešavanju putanja je:

```text
secrets/aes-key.txt
```

U `docker/docker-compose.yml` za `ingestion-service` konfiguracija pokazuje na:

```text
/run/secrets/aes-key.txt
```

a lokalni fajl se montira kao read-only volume:

```text
../secrets/aes-key.txt:/run/secrets/aes-key.txt:ro
```

U Kubernetes manifestu `k8s/ingestion.yaml` ključ se očekuje u Kubernetes Secret-u `snus-crypto-secrets`, montiranom na:

```text
/app/secrets/aes-key.txt
```

## Digitalni potpis

Digitalno potpisivanje je implementirano u `Shared.Security.RsaPayloadSigner`.

`SensorClient` potpisuje odlaznu bezbednu poruku RSA privatnim ključem. `IngestionService` proverava potpis pomoću RSA javnog ključa pre dešifrovanja i prihvatanja očitavanja.

Trenutna implementacija potpisuje tačno ovaj string:

```text
{SensorId}.{Iv}.{EncryptedPayload}
```

To znači da potpis pokriva spoljašnji `SensorId`, IV i šifrovani payload. Ako se promeni bilo koji od tih delova, provera potpisa treba da padne i `IngestionService` odbija poruku kao neispravnu.

RSA potpis koristi:

- hash algoritam: `SHA256`,
- padding: `RSASignaturePadding.Pkcs1`.

Ključevi se učitavaju iz konfiguracije:

- `SensorClient`: `Security:SensorPrivateKeyPath`
- `IngestionService`: `Security:SensorPublicKeyPath`

Lokalne razvojne putanje su:

```text
secrets/sensor-private-key.pem
secrets/sensor-public-key.pem
```

U `docker/docker-compose.yml` `ingestion-service` koristi:

```text
Security__SensorPublicKeyPath=/run/secrets/sensor-public-key.pem
```

i montira javni ključ:

```text
../secrets/sensor-public-key.pem:/run/secrets/sensor-public-key.pem:ro
```

U Kubernetes manifestu javni ključ se očekuje u Secret-u `snus-crypto-secrets`, na putanji:

```text
/app/secrets/sensor-public-key.pem
```

Važno ograničenje: trenutna implementacija koristi jedan zajednički RSA par ključeva za sve simulirane senzore. To demonstrira digitalno potpisivanje i proveru integriteta poruke, ali ne daje snažan identitet po pojedinačnom senzoru. Ako svi senzori dele isti privatni ključ, server ne može kriptografski dokazati koji je fizički senzor poslao poruku, nego samo da je poruku potpisao neko ko ima zajednički privatni ključ. Produkciona verzija bi trebalo da koristi poseban par ključeva za svaki senzor i serversku mapu `SensorId -> public key`.

## Replay zaštita

Replay zaštita se oslanja na podatke iz dešifrovanog `SensorReadingDto`:

- `Timestamp`,
- `MessageId`.

`SensorClient` za svaki senzor održava rastući `MessageId`. Pri pokretanju pokušava da pročita postojeća stanja senzora preko `GET /api/sensors` i nastavi od poslednjeg `LastMessageId`, da ne bi slučajno slao stare brojeve poruka.

`IngestionService` odbija poruku ako:

- je `Timestamp` stariji od dozvoljenog vremena,
- je `Timestamp` predaleko u budućnosti,
- je `MessageId` manji ili jednak poslednjem prihvaćenom `LastMessageId` za isti senzor.

Vremenske tolerancije su trenutno hardkodovane u `ReadingsController`:

```text
MaxMessageAge = 30 sekundi
MaxFutureSkew = 5 sekundi
```

Za poređenje `MessageId` vrednosti server koristi stanje iz memorije, a ako ga nema, čita `SensorStates` iz baze. Time se sprečava ponovno slanje stare validne poruke koja je već bila šifrovana i potpisana.

## DoS i rate limiting zaštita

Osnovni rate limiting je implementiran u `IngestionService.Services.SensorRateLimiter`.

Trenutna pravila su:

- prozor: 1 sekunda,
- maksimum: 10 poruka po `SensorId` u jednom prozoru,
- ako senzor pošalje više od 10 poruka u sekundi, smatra se da je limit prekoračen,
- senzor se privremeno blokira na 30 sekundi.

Kada je senzor blokiran, njegovo stanje dobija `BlockedUntil`. `IngestionService` odbija naredne poruke tog senzora dok je `BlockedUntil` u budućnosti. Za već blokiran senzor API vraća `423 Locked`; za poruku koja izazove rate limit vraća `429 Too Many Requests`.

Ovo ublažava jednostavan slučaj zlonamernog ili neispravnog senzora koji pokušava da preplavi sistem velikim brojem poruka. Ograničenje je per `SensorId`, pa naprednija produkciona zaštita treba da uključi i IP-based, distributed i infrastructure-level rate limiting.

## Odnos prema fault tolerance logici

`SensorState` čuva informacije koje se koriste i za bezbednosnu i za fault tolerance logiku:

- `LastMessageTime`,
- `IsActive`,
- `Quality`,
- `BlockedUntil`,
- `LastMessageId`.

Senzor se smatra aktivnim ako je poslednja poruka primljena u poslednjih 10 sekundi. Ovo se računa na osnovu `LastMessageTime`.

`ConsensusService` periodično obrađuje sačuvana očitavanja i računa konsenzus. Ako senzor više puta odstupa od konsenzusa preko podešenog praga, može biti označen kao `BAD`. Trenutna podrazumevana pravila u `ConsensusProcessor` su:

- `DeviationThreshold = 10.0`,
- `MaxConsecutiveDeviations = 3`.

Kada je senzor već označen kao `BAD`, `IngestionService` pri upisu čuva to stanje. Ako kasnije stigne poruka sa `Quality = Good`, postojeći `BAD` status se ne prepisuje običnom dolaznom porukom. Time se sprečava da senzor sam vrati svoje stanje u dobro nakon što je detektovan kao problematičan.

## SignalR notifikacije

`NotificationService` koristi SignalR za real-time notifikacije alarma.

Tok alarma je:

1. `IngestionService` primi, validira i prihvati senzorsko očitavanje.
2. Ako `AlarmPriority` nije `None`, `IngestionService` šalje `AlarmNotificationDto` na `NotificationService`.
3. `NotificationService` prima alarm na `POST /api/notifications/alarm`.
4. `NotificationService` objavljuje alarm svim SignalR klijentima preko huba:

```text
/alarmHub
```

`MonitoringClient` se podrazumevano povezuje na:

```text
http://localhost:5100/alarmHub
```

i sluša SignalR event:

```text
AlarmReceived
```

Trenutna implementacija nema pun authentication/authorization sloj za SignalR hub ili API endpoint za notifikacije. `NotificationService` poziva `UseAuthorization()`, ali u kodu nema konfigurisanih auth šema niti `[Authorize]` pravila. CORS politika dozvoljava bilo koji origin uz credentials. Lokalni i Docker primeri koriste HTTP adrese; `UseHttpsRedirection()` postoji u servisima, ali TLS terminacija i sertifikati nisu posebno konfigurisani u projektu.

## Rizici pri korišćenju mrežne adrese umesto localhost-a

Kada se umesto `localhost` koristi mrežna adresa, povećava se površina napada:

- saobraćaj može izaći van lokalne mašine ili van očekivane mreže,
- otvoreni portovi mogu biti dostupni drugim mašinama,
- HTTP bez TLS-a i dalje otkriva metadata, endpoint-e i obrasce pristupa,
- napadač može pokušati slanje velikog broja zahteva na javno dostupan port,
- tajne i ključevi ne smeju biti commit-ovani u repozitorijum,
- slabi ili deljeni ključevi smanjuju garanciju identiteta senzora,
- Docker i Kubernetes portove treba izlagati samo kada su stvarno potrebni.

Iako je payload senzorskog očitavanja šifrovan, sama HTTP konekcija u lokalnim primerima nije zaštićena TLS-om. Zbog toga mrežni posmatrač i dalje može videti IP adrese, portove, URL putanje, veličinu zahteva, vreme slanja i status komunikacije.

## Ograničenja trenutne implementacije

Realna ograničenja trenutne verzije su:

- demo tajne su lokalni fajlovi u `secrets/` i moraju se generisati pre pokretanja,
- svi simulirani senzori koriste isti RSA par ključeva,
- nema snažne kriptografske identifikacije po pojedinačnom senzoru,
- nema punog authentication/authorization sloja za API endpoint-e,
- nema certificate-based TLS terminacije konfigurisane u projektu,
- rate limiting je in-memory i per `SensorId`,
- rate limiting stanje nije distribuirano između više instanci `IngestionService`,
- replay provera zavisi od `Timestamp` i monotono rastućeg `MessageId`,
- AES implementacija ne koristi eksplicitno AEAD režim kao AES-GCM,
- CORS za `NotificationService` je široko otvoren,
- ovo je studentska implementacija, a ne production-grade security sistem.

## Preporuke za produkcionu verziju

Za produkcionu verziju preporučuje se:

- koristiti HTTPS/TLS za svu komunikaciju,
- uvesti poseban RSA/ECDSA par ključeva po senzoru,
- održavati serversku mapu `SensorId -> public key`,
- uvesti rotaciju ključeva,
- tajne čuvati u Docker/Kubernetes secrets, cloud secret manager-u ili vault sistemu,
- ne držati privatne ključeve u image-u ili repozitorijumu,
- dodati strogu autentifikaciju i autorizaciju za API-je i SignalR hub,
- razmotriti mTLS za komunikaciju servisa,
- koristiti centralizovan i distribuiran rate limiting,
- dodati IP-based i mrežni rate limiting na gateway/load balancer sloju,
- dodati audit log za bezbednosne događaje kao što su invalid signature, replay rejection i rate-limit block,
- uvesti centralizovani monitoring, alerting i korelaciju logova.

## Brza provjera

Pre pokretanja potrebno je da postoje lokalni secret fajlovi:

```text
secrets/aes-key.txt
secrets/sensor-private-key.pem
secrets/sensor-public-key.pem
```

Pokretanje infrastrukture i servisa:

```bash
docker compose -f docker/docker-compose.yml up -d postgres
dotnet run --project src/NotificationService/NotificationService.csproj --launch-profile http
dotnet run --project src/IngestionService/IngestionService.csproj --launch-profile http
```

Normalno slanje senzorskih očitavanja:

```bash
dotnet run --project src/SensorClient/SensorClient.csproj
```

DoS/rate-limit demo iz `SensorClient` koda:

```bash
dotnet run --project src/SensorClient/SensorClient.csproj -- --dos-demo --dos-burst-count 15
```

Očekivano ponašanje je da senzor koji šalje burst pređe limit od 10 poruka u sekundi, dobije `429 Too Many Requests`, a zatim bude privremeno blokiran do `BlockedUntil`.

Provera stanja senzora preko API-ja:

```bash
curl http://localhost:5095/api/sensors
```

Provera `BlockedUntil` direktno u bazi:

```bash
docker compose -f docker/docker-compose.yml exec -T postgres psql -U snus -d snus_sensor_monitoring -c 'select "SensorId", "BlockedUntil", "LastMessageId", "Quality" from "SensorStates" order by "SensorId";'
```

Za replay i potpis proveriti logove `IngestionService`. Kod loguje poruke kao što su:

```text
Invalid signature for SensorId=...
Reading rejected by replay protection...
Sensor ... exceeded rate limit and is blocked until ...
```

Normalni `SensorClient` ne sadrži poseban režim za slanje namerno pokvarenog potpisa, pa se invalid signature scenario proverava samo ručno izmenjenim zahtevom ili posebnim test klijentom.
