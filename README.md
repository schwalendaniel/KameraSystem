# Kameraüberwachung

Die Anwendung ist eine lokale ASP.NET-Core-Webanwendung. Im Browser kann eine
verfügbare Kamera ausgewählt und deren Livebild angezeigt werden. Die
Bewegungserkennung vergleicht aufeinanderfolgende Videobilder auf einem
320-px-Analyse-Canvas (`#analysis`). Bei Bewegung wird höchstens alle zwei
Sekunden ein JPEG-Bild in voller nativer Kameraauflösung über ein separates
Capture-Canvas (`#capture`) an das Backend übertragen (der Browser fordert
bevorzugt bis zu 3840×2160 px an und fällt bei Bedarf automatisch auf die
Standardauflösung zurück) und im Ordner `SurveillanceBackend/captures`
gespeichert.

Ein Hintergrunddienst überwacht diesen Ordner. Aufnahmen werden nach 72
Stunden gelöscht. Zusätzlich werden immer die ältesten Aufnahmen entfernt,
falls die Gesamtgröße der gespeicherten JPEGs 20 GB überschreitet. Die
Bereinigung läuft beim Start und anschließend einmal pro Minute.

## Starten

```bash
dotnet run --project SurveillanceBackend
```

Danach die in der Konsole angegebene URL im Browser öffnen. Für den
Kamerazugriff muss die Seite über `https://localhost` oder `localhost`
aufgerufen werden. Beim ersten Start muss der Browser den Kamerazugriff
erlauben. Klicke anschließend auf **Kamera starten**. Falls vorher einmal
„Blockieren“ ausgewählt wurde, muss die Berechtigung über das Kamera- oder
Schlosssymbol links neben der URL wieder auf „Zulassen“ gesetzt werden.

## E-Mail-Passwort ohne Code und ohne Umgebungsvariablen

Das Gmail-App-Passwort wird **nicht** im Quellcode gespeichert und muss auch
nicht als Umgebungsvariable gesetzt werden. Es gibt zwei saubere Wege:

1. **Lokal in der Entwicklung (`dotnet user-secrets`):**
   ```bash
   dotnet user-secrets set "Email:SmtpPassword" "<gmail-app-passwort>" --project SurveillanceBackend
   ```
   Das Geheimnis liegt außerhalb des Git-Repositories im lokalen User-Secrets-Speicher.

2. **Über eine lokale, git-ignorierte Konfigurationsdatei (`SurveillanceBackend/appsettings.Local.json`):**
   ```json
   {
     "Email": {
       "SmtpPassword": "<gmail-app-passwort>"
     }
   }
   ```

## Tests

```bash
dotnet test
```

## Dauerbetrieb mit systemd

Für den Produktivbetrieb unter Linux liegt unter `deploy/surveillance-backend.service`
eine passende `systemd`-Unit-Vorlage (mit automatischem Neustart über
`Restart=always`, `RestartSec=5` und `ASPNETCORE_ENVIRONMENT=Production`).

Vor dem Start Pfade und Benutzer in der Unit-Datei an die eigene Umgebung
anpassen und die SMTP-Zugangsdaten in der konfigurierten `EnvironmentFile`
(z. B. `/etc/surveillance/surveillance-backend.env`) hinterlegen:

```ini
CAMERA_SMTP_PASSWORD=<gmail-app-passwort>
```

Anschließend Unit installieren und aktivieren:

```bash
sudo cp deploy/surveillance-backend.service /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now surveillance-backend.service
```
