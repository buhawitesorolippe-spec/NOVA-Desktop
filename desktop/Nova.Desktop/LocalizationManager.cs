using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Nova.Desktop;

internal static class LocalizationManager
{
    private static readonly ConditionalWeakTable<DependencyObject, HashSet<DependencyProperty>> Observed = new();
    private static readonly Dictionary<string, string> GermanToEnglish = new(StringComparer.Ordinal)
    {
        ["Neuer Chat"] = "New chat",
        ["Hilf mir, eine Idee auszuarbeiten."] = "Help me develop an idea.",
        ["Hilf mir, etwas zu schreiben oder zu bearbeiten."] = "Help me write or edit something.",
        ["Wie spät ist es?"] = "What time is it?",
        ["VERLAUF"] = "HISTORY",
        ["Lokal & privat"] = "Local & private",
        ["Deine GGUF-Chats bleiben hier"] = "Your GGUF chats stay on this device",
        ["Einstellungen"] = "Settings",
        ["Seitenleiste ein-/ausblenden"] = "Show/hide sidebar",
        ["Chat"] = "Chat",
        ["⧉  Kopieren"] = "⧉  Copy",
        ["Antwort in die Zwischenablage kopieren"] = "Copy response to clipboard",
        ["Antwort in die Zwischenablage kopiert."] = "Response copied to clipboard.",
        ["Die Antwort konnte nicht in die Zwischenablage kopiert werden."] = "The response could not be copied to the clipboard.",
        ["Kopieren fehlgeschlagen"] = "Copy failed",
        ["NOVA · Berechtigung"] = "NOVA · Permission",
        ["Überspringen"] = "Skip",
        ["Ja"] = "Yes",
        ["Software installieren?"] = "Install software?",
        ["Programm / SDK:"] = "Program / SDK:",
        ["Quelle:"] = "Source:",
        ["Datei:"] = "File:",
        ["Ziel:"] = "Destination:",
        ["Nach deiner Zustimmung lädt NOVA die Datei herunter und startet den Installer. UAC-, Sicherheits-, Lizenz- und interaktive Installer-Abfragen werden nicht umgangen oder automatisch bestätigt."] = "After you approve, NOVA downloads the file and starts the installer. UAC, security, license, and interactive installer prompts are not bypassed or automatically accepted.",
        ["Installation abgelehnt; es wurde nichts heruntergeladen oder gestartet."] = "Installation declined; nothing was downloaded or started.",
        ["Installer-Download"] = "Installer download",
        ["Installer wird gestartet"] = "Starting installer",
        ["Der Installer läuft möglicherweise weiter; NOVA hat ihn nicht beendet. Der Coder-Auftrag wurde abgebrochen."] = "The installer may still be running; NOVA did not terminate it. The Coder task was cancelled.",
        ["Installer-Prozess beendet (Exitcode 0)."] = "Installer process exited (code 0).",
        ["Installer-Prozess beendet mit Exitcode"] = "Installer process exited with code",
        ["Entwicklungswerkzeug installieren?"] = "Install development tool?",
        ["Entwicklungswerkzeug installieren"] = "Installing development tool",
        ["Projektaufgabe ausführen?"] = "Run project task?",
        ["Werkzeug:"] = "Tool:",
        ["Herausgeber:"] = "Publisher:",
        ["Paket-ID:"] = "Package ID:",
        ["Installationsquelle:"] = "Installation source:",
        ["Befehl:"] = "Command:",
        ["Nach deiner Zustimmung startet NOVA winget interaktiv. NOVA akzeptiert keine Lizenzvereinbarungen, umgeht keine UAC-Abfragen und bestätigt keine Installer-Dialoge."] = "After you approve, NOVA starts winget interactively. NOVA does not accept license agreements, bypass UAC prompts, or confirm installer dialogs.",
        ["Build- und Testbefehle können Projektcode ausführen und Abhängigkeiten aus dem Internet laden. Fahre nur fort, wenn du den Projektdateien vertraust."] = "Build and test commands can execute project code and download dependencies from the internet. Continue only if you trust the project files.",
        ["✎  Bearbeiten"] = "✎  Edit",
        ["↻  Neu generieren"] = "↻  Regenerate",
        ["Antwort löschen"] = "Delete response",
        ["Nutzernachricht bearbeiten und Antwort neu erstellen"] = "Edit the user message and generate a new response",
        ["Diese Antwort neu generieren"] = "Regenerate this response",
        ["Diese Antwort und folgende Nachrichten löschen"] = "Delete this response and following messages",
        ["Diese Nachricht und alle folgenden Chat-Nachrichten werden aus dem Verlauf entfernt. Der Nachrichtentext wird zum Bearbeiten in das Eingabefeld übernommen."] = "This message and all following chat messages will be removed from the conversation. The message text will be placed in the input field for editing.",
        ["Angehängte Dateien werden nicht automatisch erneut angefügt. Du kannst sie nach dem Bearbeiten erneut auswählen."] = "Attachments will not be added again automatically. You can select them again after editing.",
        ["Der aktuelle Eingabetext wird dabei ersetzt."] = "The current input text will be replaced.",
        ["Nachricht bearbeiten"] = "Edit message",
        ["Nachricht zurückgenommen. Du kannst den Text bearbeiten und erneut senden."] = "Message retracted. You can edit the text and send it again.",
        ["Für diese Antwort wurde keine vorherige Nutzernachricht gefunden."] = "No preceding user message was found for this response.",
        ["Diese Antwort und alle späteren Nachrichten werden entfernt; NOVA beantwortet die vorherige Nutzernachricht erneut."] = "This response and all later messages will be removed; NOVA will answer the preceding user message again.",
        ["Antwort neu generieren"] = "Regenerate response",
        ["Antwort wird neu generiert …"] = "Regenerating response …",
        ["Diese Antwort und alle Nachrichten danach werden aus dem Verlauf entfernt. Die vorherige Nutzernachricht bleibt erhalten."] = "This response and all messages after it will be removed from the conversation. The preceding user message will remain.",
        ["Antwort gelöscht. Die vorherige Nutzernachricht bleibt im Verlauf."] = "Response deleted. The preceding user message remains in the conversation.",
        ["Warte, bis die aktuelle Antwort fertig ist."] = "Wait for the current response to finish.",
        ["Die Nachricht passt nicht zum gespeicherten Gesprächsverlauf."] = "The message does not match the saved conversation history.",
        ["Verlauf konnte nicht aktualisiert werden."] = "The conversation history could not be updated.",
        ["✦  Research"] = "✦  Research",
        ["⌘  Coder"] = "⌘  Coder",
        ["Aufgabe abbrechen"] = "Cancel task",
        ["Modell wechseln"] = "Change model",
        ["Bereit, wenn du es bist."] = "Ready when you are.",
        ["▧    Eine Idee ausarbeiten"] = "▧    Develop an idea",
        ["✎    Etwas schreiben oder bearbeiten"] = "✎    Write or edit something",
        ["◷    Frag mich etwas"] = "◷    Ask me something",
        ["■  Sprache abbrechen"] = "■  Stop speech",
        ["Dateien zum nächsten Prompt hinzufügen"] = "Add files to the next prompt",
        ["Nachricht schreiben (Enter zum Senden, Shift+Enter für neue Zeile)"] = "Write a message (Enter to send, Shift+Enter for a new line)",
        ["Spracheingabe starten"] = "Start voice input",
        ["Senden"] = "Send",
        ["Senden  ↑"] = "Send  ↑",
        ["NOVA kann Fehler machen. Prüfe wichtige Informationen bitte selbst."] = "NOVA can make mistakes. Please verify important information.",
        ["Lernzusammenfassung"] = "Study summary",
        ["Research abbrechen"] = "Cancel research",
        ["＋  Dateien auswählen"] = "＋  Select files",
        ["Auswahl leeren"] = "Clear selection",
        ["Noch keine Dateien ausgewählt"] = "No files selected",
        ["Eingaben"] = "Sources",
        ["PDF exportieren"] = "Export PDF",
        ["Fachgrafiken"] = "Technical illustrations",
        ["Offene Webquellen"] = "Open web sources",
        ["Zusammenfassung starten"] = "Start summary",
        ["Dein Fokus für die Zusammenfassung"] = "Your summary focus",
        ["Fokus leeren"] = "Clear focus",
        ["Lokales Modellprofil"] = "Local model profile",
        ["Noch keine Änderungen vorbereitet."] = "No changes prepared yet.",
        ["Änderungen übernehmen …"] = "Apply changes …",
        ["Verwerfen"] = "Discard",
        ["Projekt"] = "Project",
        ["Änderungen"] = "Changes",
        ["Modellprofil"] = "Model profile",
        ["Haupt-Orchestrator"] = "Main orchestrator",
        ["Sub-Agenten"] = "Sub-agents",
        ["Hauptmodell"] = "Main model",
        ["Hauptmodell: CPU, etwa 0 GiB VRAM."] = "Main model: CPU, about 0 GiB VRAM.",
        ["Hauptmodellgröße nicht verfügbar."] = "Main model size unavailable.",
        ["VRAM-Schätzung (grob)"] = "VRAM estimate (rough)",
        ["VRAM-Schätzung wird ermittelt …"] = "Estimating VRAM …",
        ["GGUF-Gewichte im RAM"] = "GGUF weights in RAM",
        ["CPU-RAM bei CPU-Zuweisung"] = "CPU RAM when assigned to CPU",
        ["automatische GPU-/CPU-Zuweisung"] = "automatic GPU/CPU assignment",
        ["keine"] = "none",
        ["parallel"] = "in parallel",
        ["nacheinander"] = "sequentially",
        ["GPU frei"] = "GPU free",
        ["NVIDIA-GPU frei"] = "NVIDIA GPU free",
        ["nicht ermittelbar"] = "unavailable",
        ["CPU-Fallback bei Start-/Ladefehlern verfügbar; nicht bei späteren Inferenzfehlern."] =
            "CPU fallback available on startup/load failures; not on later inference errors.",
        ["VRAM-Schätzung passt voraussichtlich."] = "The VRAM estimate should fit.",
        ["VRAM-Schätzung überschreitet den freien Speicher wahrscheinlich; CPU-Fallback bei Ladefehler."] =
            "The VRAM estimate likely exceeds free memory; CPU fallback if loading fails.",
        ["VRAM-Schätzung ist grenzwertig; CPU-Fallback nur bei Start-/Ladefehler."] =
            "The VRAM estimate is borderline; CPU fallback only on startup/load failure.",
        ["Hauptmodell läuft bereits auf CPU."] = "Main model is already running on CPU.",
        ["Keine CPU-Runtime für automatischen Fallback gefunden."] =
            "No CPU runtime found for automatic fallback.",
        ["maximal; tatsächliche Offload-Menge kann kleiner sein"] =
            "maximum; actual offload may be lower",
        ["GPU-Layer angefordert"] = "GPU layers requested",
        ["Schätzung aus GGUF-Dateigröße und einer breiten KV-/Runtime-Reserve; kein Messwert. Tatsächlicher VRAM hängt von Modellarchitektur, Kontext, GPU-Layern und anderer GPU-Auslastung ab. NOVA priorisiert für Hauptmodell und Agents dedizierte GPUs, wenn genügend Speicher verfügbar ist. Integrierte GPUs werden nur als Speicher-Overflow genutzt; dafür muss ihr Benchmark mindestens 15 % schneller als CPU sein. Benchmarks werden gespeichert. Bei einem Agent-GPU-Startfehler wird dieser Agent auf CPU gestartet."] =
            "Estimate based on GGUF file size and a broad KV/runtime reserve; not a measurement. Actual VRAM depends on model architecture, context, GPU layers, and other GPU usage. NOVA prioritizes dedicated GPUs for the main model and agents when sufficient memory is available. Integrated GPUs are only used as memory overflow, and only when their benchmark is at least 15% faster than CPU. Benchmarks are cached. If an agent fails to start on GPU, it starts on CPU.",
        ["Sub-Agenten werden anhand gespeicherter CPU-/GPU-Benchmarks zugewiesen. Chat-/Instruct-Modelle sind für strukturierte Reviews empfohlen, aber Coder-Modelle sind nicht zwingend."] =
            "Sub-agents are assigned using cached CPU/GPU benchmarks. Chat/Instruct models are recommended for structured reviews, but Coder models are not required.",
        ["Agenten"] = "Agents",
        ["Live-Agentenübersicht"] = "Live agent overview",
        ["Aufgaben, Zuweisungen und Nachrichten des aktuellen Coder-Laufs."] =
            "Tasks, assignments, and messages from the current Coder run.",
        ["Nicht konfiguriert"] = "Not configured",
        ["Wartet"] = "Waiting",
        ["Keine Messung"] = "No measurement",
        ["Kommunikation und Diagnostik"] = "Communication and diagnostics",
        ["Zeitstempel, Sender/Empfänger, Bearbeitungsdauer und Tokenrate."] =
            "Timestamps, sender/recipient, duration, and token rate.",
        ["Warte auf einen Coder-Auftrag."] = "Waiting for a Coder task.",
        ["Bereit"] = "Ready",
        ["Geplant"] = "Planned",
        ["Zugewiesen"] = "Assigned",
        ["Server startet"] = "Starting server",
        ["Worker starten"] = "Starting workers",
        ["Worker arbeiten parallel"] = "Workers running in parallel",
        ["Peer-Reviews parallel"] = "Peer reviews in parallel",
        ["Integration"] = "Integration",
        ["Auftrag gestartet"] = "Task started",
        ["Fertig"] = "Done",
        ["Fehler"] = "Error",
        ["Abgebrochen"] = "Cancelled",
        ["Vorschlag fertig"] = "Proposal complete",
        ["Review fehlgeschlagen"] = "Review failed",
        ["Befunde"] = "Findings",
        ["PASS"] = "PASS",
        ["VRAM-Status jetzt aktualisieren"] = "Refresh VRAM status now",
        ["Sub-Agent hinzufügen"] = "Add sub-agent",
        ["Sub-Agent entfernen"] = "Remove sub-agent",
        ["Wähle ein verfügbares lokales GGUF-Modell als Prüf-Agent."] = "Choose an available local GGUF model as a review agent.",
        ["Haupt-Coder implementiert; Sub-Agenten prüfen Vorschläge nacheinander."] = "The main coder implements; sub-agents review proposals sequentially.",
        ["Sub-Agenten teilen die Aufgabe parallel auf und prüfen das integrierte Ergebnis."] = "Sub-agents split the task in parallel and review the integrated result.",
        ["Review prüft nacheinander; Mesh teilt Aufgaben parallel auf. Änderungen bleiben unter NOVAs Kontrolle."] = "Review checks sequentially; Mesh splits tasks in parallel. Changes remain under NOVA's control.",
        ["Review-Preset aktiviert: Sub-Agenten prüfen den Vorschlag nacheinander."] = "Review preset enabled: sub-agents inspect the proposal sequentially.",
        ["Mesh-Preset aktiviert: Sub-Agenten bearbeiten Teilaufgaben parallel."] = "Mesh preset enabled: sub-agents work on subtasks in parallel.",
        ["Ein gespeicherter Sub-Agent ist nicht erreichbar."] = "A saved sub-agent is unavailable.",
        ["gespeicherte Sub-Agenten sind nicht erreichbar."] = "saved sub-agents are unavailable.",
        ["Wähle ein verfügbares lokales Modellprofil."] = "Choose an available local model profile.",
        ["Projektordner"] = "Project folder",
        ["Kontextordner (nur lesen)"] = "Context folders (read only)",
        ["Kontextordner hinzufügen"] = "Add context folder",
        ["Ausgewählte Kontextordner entfernen"] = "Remove selected context folders",
        ["Aktualisieren"] = "Refresh",
        ["Ordner wählen …"] = "Choose folder …",
        ["Projektdateien"] = "Project files",
        ["Noch nicht geladen"] = "Not loaded yet",
        ["Dateivorschau"] = "File preview",
        ["Diktieren"] = "Dictate",
        ["Stoppen"] = "Stop",
        ["Erkennung …"] = "Recognizing …",
        ["Verarbeite das Diktat …"] = "Processing dictation …",
        ["Das deutsche Vosk-Modell wird aus dem NOVA-Paket bereitgestellt …"] = "Preparing the German Vosk model from the NOVA package …",
        ["Das deutsche Vosk-Modell (ca. 45 MB) wird einmalig heruntergeladen …"] = "Downloading the German Vosk model (about 45 MB) for first use …",
        ["Vosk-Modellarchiv wurde lokal bereitgestellt."] = "Vosk model archive is ready locally.",
        ["Vosk-Modell wird geprüft und lokal installiert …"] = "Verifying and installing the Vosk model locally …",
        ["Deutsches Offline-Sprachmodell ist bereit."] = "German offline speech model is ready.",
        ["Beende zuerst die Spracheingabe im Chat, bevor du ein anderes Feld diktierst."] = "Stop chat voice input before dictating into another field.",
        ["Beende zuerst die aktuelle Diktieraufnahme."] = "Stop the current dictation first.",
        ["Diktat abgebrochen."] = "Dictation cancelled.",
        ["Diktat übernommen; Teile waren unsicher. Bitte prüfen."] = "Dictation added; some parts were uncertain. Please review.",
        ["Diktat wurde in das Eingabefeld übernommen."] = "Dictation was added to the input field.",
        ["Sprache erkannt. Nachricht wird gesendet …"] = "Speech recognized. Sending message …",
        ["Sprache erkannt, aber kein Text erreichte die Mindestkonfidenz. Prüfe Mikrofonpegel und Erkennungssprache."] = "Speech was detected, but no text met the minimum confidence. Check the microphone level and recognition language.",
        ["Diktat übernommen; Teile waren unsicher. Bitte prüfen und anschließend selbst senden."] = "Dictation added; some parts were uncertain. Review it before sending.",
        ["Keine Sprache erkannt. Prüfe das aktive Mikrofon, den Eingangspegel und die Erkennungssprache; nutze bei Bedarf den Mikrofontest in den Einstellungen."] = "No speech was recognized. Check the active microphone, input level, and recognition language; use the microphone test in settings if needed.",
        ["Enter zum Senden · Shift+Enter für neue Zeile"] = "Enter to send · Shift+Enter for a new line",
        ["EINSTELLUNGEN"] = "SETTINGS",
        ["NOVA anpassen"] = "Customize NOVA",
        ["DARSTELLUNG"] = "APPEARANCE",
        ["Farbschema"] = "Theme",
        ["Dunkel"] = "Dark",
        ["Hell"] = "Light",
        ["Gilt für NOVA, Einstellungen und Dialogfenster. Die Titelleiste wird ebenfalls angepasst."] = "Applies to NOVA, settings, and dialogs. The title bar is updated too.",
        ["Sprache"] = "Language",
        ["Deutsch"] = "German",
        ["Englisch"] = "English",
        ["MODELL"] = "MODEL",
        ["Modell-Anbieter"] = "Model provider",
        ["Lokal mit llama.cpp (GGUF)"] = "Local with llama.cpp (GGUF)",
        ["Google Gemini (Cloud)"] = "Google Gemini (cloud)",
        ["DeepSeek (Cloud)"] = "DeepSeek (cloud)",
        ["OpenRouter (Cloud, viele Modelle)"] = "OpenRouter (cloud, many models)",
        ["Hugging Face (Cloud)"] = "Hugging Face (cloud)",
        ["Lokales Modell"] = "Local model",
        ["Suchordner:"] = "Search folder:",
        ["Ordner öffnen"] = "Open folder",
        ["Den Ordner öffnen, aus dem NOVA lokale Modelle lädt."] = "Open the folder NOVA uses to load local models.",
        ["Der Ordner models und zusätzliche Ordner (auch Server-/NAS-UNC-Pfade) werden einschließlich aller Unterordner durchsucht. Sie müssen erreichbar und lesbar sein."] = "The models folder and additional folders (including server/NAS UNC paths) are searched recursively. They must be reachable and readable.",
        ["Zusätzliche Modellordner (lokal oder Server/NAS)"] = "Additional model folders (local or server/NAS)",
        ["Entfernen"] = "Remove",
        ["Ordner hinzufügen …"] = "Add folder …",
        ["Lokale Modell-Presets"] = "Local model presets",
        ["Preset übernehmen"] = "Apply preset",
        ["Pfad zu llama-server.exe"] = "Path to llama-server.exe",
        ["Durchsuchen …"] = "Browse …",
        ["Vision-Projektor (mmproj, optional)"] = "Vision projector (mmproj, optional)",
        ["Cloud-Modell-ID"] = "Cloud model ID",
        ["API-Schlüssel"] = "API key",
        ["Schlüssel löschen"] = "Delete key",
        ["AUTOMATISIERUNG UND BERECHTIGUNGEN"] = "AUTOMATION AND PERMISSIONS",
        ["Dateien im NOVA-Arbeitsordner ohne Einzelbestätigung erstellen/überschreiben"] = "Create/overwrite files in the NOVA workspace without individual confirmation",
        ["SPRACHE UND EIN-/AUSGABE"] = "LANGUAGE AND AUDIO",
        ["Text-to-Speech: Antworten vorlesen"] = "Text-to-speech: read responses aloud",
        ["Mikrofon"] = "Microphone",
        ["Mikrofonpegel in NOVA"] = "Microphone level in NOVA",
        ["Lautsprecher"] = "Speaker",
        ["Windows-Stimme"] = "Windows voice",
        ["Sprechtempo"] = "Speech rate",
        ["Lautstärke"] = "Volume",
        ["Erkennungssprache"] = "Speech recognition language",
        ["Deutsch (de-DE)"] = "German (de-DE)",
        ["English (en-US)"] = "English (en-US)",
        ["Erkennungs-Konfidenz (0–1)"] = "Recognition confidence (0–1)",
        ["Antwortformat"] = "Response format",
        ["Freier Text"] = "Plain text",
        ["JSON-Objekt"] = "JSON object",
        ["Mikrofon testen"] = "Test microphone",
        ["Stimme testen"] = "Test voice",
        ["Windows-Audioeinstellungen"] = "Windows sound settings",
        ["PROMPT"] = "PROMPT",
        ["System Prompt"] = "System prompt",
        ["KONTEXT UND LEISTUNG"] = "CONTEXT AND PERFORMANCE",
        ["Kontextlänge (Tokens)"] = "Context length (tokens)",
        ["GPU-Layer (0 = CPU)"] = "GPU layers (0 = CPU)",
        ["GPU-Layer automatisch bis zum VRAM-Limit nutzen"] = "Automatically use GPU layers up to the VRAM limit",
        ["CPU-Threads"] = "CPU threads",
        ["Batch-Größe"] = "Batch size",
        ["Physische Batch-Größe"] = "Physical batch size",
        ["Parallele Anfragen"] = "Parallel requests",
        ["Flash Attention aktivieren"] = "Enable Flash Attention",
        ["Modell im Arbeitsspeicher halten (mlock)"] = "Keep model in memory (mlock)",
        ["Kontext bei Bedarf fortschreiben"] = "Shift context when needed",
        ["GENERIERUNG UND NACHDENKEN"] = "GENERATION AND REASONING",
        ["Temperatur (0 bis 2)"] = "Temperature (0 to 2)",
        ["Maximale Antwortlänge"] = "Maximum response length",
        ["Lokales Denkbudget (0 = aus)"] = "Local reasoning budget (0 = off)",
        ["Stop-Sequenzen (eine pro Zeile)"] = "Stop sequences (one per line)",
        ["Abbrechen"] = "Cancel",
        ["Speichern"] = "Save",
        ["Automatisch (Systemstimme)"] = "Automatic (system voice)",
        ["Erneut versuchen"] = "Try again",
        ["Erkannt:"] = "Recognized:",
        ["Spracheingabe fehlgeschlagen: "] = "Voice input failed: ",
        ["Diktat konnte nicht gestartet werden: "] = "Could not start dictation: ",
        ["NOVA-Einstellungen"] = "NOVA Settings",
        ["Diese Unterhaltung mit ausdrücklicher Freigabe als KI-Kontext verwenden"] = "Use this conversation as AI context with your explicit approval",
        ["Diese Unterhaltung löschen"] = "Delete this conversation",
        ["Lokale Recherche und Zusammenfassung"] = "Local research and summarization",
        ["Code im NOVA-Workspace entwerfen und prüfen"] = "Draft and review code in the NOVA workspace",
        ["Laufende Chat-, Research- oder Coder-Aufgabe abbrechen"] = "Cancel the current chat, research, or coding task",
        ["Modell wird gesucht …"] = "Searching for a model …",
        ["Laufende und vorgemerkte Sprachausgabe abbrechen"] = "Stop current and queued speech",
        ["Lokale Sprachausgabe ist aktiv."] = "Local speech output is active.",
        ["Erstellt aus bis zu 50 Dateien und optional offen lizenzierten Webquellen. Themen stehen direkt im Titel; Fachgrafiken werden immer ergänzt und das Ergebnis kann vor dem PDF-Export bearbeitet werden. PDFs dürfen jeweils bis zu 300 Seiten umfassen; insgesamt werden höchstens 10.000.000 Textzeichen verarbeitet. Audio wird mit Vosk lokal transkribiert. Wähle lokal oder den Cloudanbieter aus den Einstellungen; vor einer Cloudübertragung fragt NOVA ausdrücklich nach."] = "Create a study summary from up to 50 files and, optionally, openly licensed web sources. The topic appears directly in the title; technical illustrations are always included, and the result can be edited before PDF export. PDFs may contain up to 300 pages each; a maximum of 10,000,000 text characters is processed in total. Audio is transcribed locally with Vosk. Choose a local or cloud provider in settings; NOVA always asks before sending data to a cloud provider.",
        ["Das ausgewählte lokale Modell wird nur für Research geladen."] = "The selected local model is loaded for research only.",
        ["Laufende Research-Verarbeitung abbrechen"] = "Cancel the current research task",
        ["Fokus per Mikrofon diktieren"] = "Dictate the focus using your microphone",
        ["Gespeicherten Fokus einschließlich Seitenwunsch zurücksetzen"] = "Reset the saved focus, including the page limit",
        ["Fokus, Detailtiefe oder Ausgabeform; erforderlich, wenn Offene Webquellen aktiviert ist. Beispiel: Buchführungspflicht nach HGB und AO."] = "Specify the topic, level of detail, or output format; required when Open web sources is enabled. Example: bookkeeping obligations under the German Commercial Code and Fiscal Code.",
        ["Optional: Wenn aktiviert, fügt NOVA zu den Themenabschnitten lokale Fachdiagramme hinzu und ergänzt passende frei lizenzierte Commons-Grafiken. Die lokalen Diagramme bleiben auch ohne Internet verfügbar; Quellen, Urheber und Lizenzen werden im PDF genannt."] = "Optional: when enabled, NOVA adds local technical diagrams to topic sections and supplements them with suitable freely licensed Commons images. Local diagrams are available offline; sources, creators, and licenses are listed in the PDF.",
        ["Optional: durchsucht ausschließlich die deutschsprachige Wikipedia (CC BY-SA 4.0). NOVA überträgt nur dein Thema, nie Inhalte deiner PDF-Dateien, an die Suche. Die Texte bleiben urheberrechtlich geschützt; bei Weitergabe gelten Namensnennung und ShareAlike. Quellen, Lizenz und Versionsverlauf werden im Dokument angegeben."] = "Optional: searches only the German-language Wikipedia (CC BY-SA 4.0). NOVA sends only your topic—not the contents of your PDF files—to the search. The text remains copyrighted; attribution and share-alike terms apply when redistributing. Sources, license, and revision history are listed in the document.",
        ["Die vollständige Lernzusammenfassung kann vor dem PDF-Export bearbeitet werden. Überschriften mit #, ## und ### werden im PDF als Hierarchie formatiert."] = "Edit the complete study summary before exporting it to PDF. Headings with #, ##, and ### are formatted as a hierarchy in the PDF.",
        ["Unterstützt: PDF, Text/Markdown/Code, PNG/JPEG/WebP sowie WAV/MP3/M4A/AAC/WMA/FLAC. Audio wird lokal mit Vosk transkribiert. Bei Cloudauswahl wird auch das Transkript nur nach Bestätigung übertragen. Video und YouTube werden nicht transkribiert."] = "Supported: PDF, text/Markdown/code, PNG/JPEG/WebP, and WAV/MP3/M4A/AAC/WMA/FLAC. Audio is transcribed locally with Vosk. If a cloud provider is selected, the transcript is sent only after confirmation. Video and YouTube are not transcribed.",
        ["＋ Neuer Chat"] = "＋ New chat",
        ["＋ Neuer Coder-Chat"] = "＋ New coder chat",
        ["CODER-VERLAUF"] = "CODER HISTORY",
        ["Unterhaltungen bleiben getrennt nach Projektordner gespeichert."] = "Conversations are saved separately by project folder.",
        ["Diese Coder-Unterhaltung löschen"] = "Delete this coding conversation",
        ["Coder-Unterhaltung geladen."] = "Coder conversation loaded.",
        ["Coder-Verlauf konnte nicht gespeichert werden: "] = "Could not save coder history: ",
        ["Coder-Unterhaltung wechseln"] = "Switch coding conversation",
        ["Coder-Unterhaltung wird verwendet"] = "Coding conversation in use",
        ["Der nicht übernommene Änderungsvorschlag wird verworfen. Die Projektdateien wurden noch nicht geändert. Fortfahren?"] = "The unapplied change proposal will be discarded. Project files have not been changed. Continue?",
        ["Der nicht übernommene Änderungsvorschlag wird ebenfalls verworfen; Projektdateien werden dadurch nicht gelöscht."] = "The unapplied change proposal will also be discarded; project files will not be deleted.",
        ["Möchtest du die Coder-Unterhaltung dauerhaft löschen?"] = "Do you want to permanently delete this coding conversation?",
        ["Dieser Schritt kann nicht rückgängig gemacht werden."] = "This action cannot be undone.",
        ["Coder-Unterhaltung wurde gelöscht."] = "Coding conversation deleted.",
        ["Diese Coder-Unterhaltung ist nicht mehr verfügbar."] = "This coding conversation is no longer available.",
        ["Diese Coder-Unterhaltung wurde bereits gelöscht oder ist nicht mehr verfügbar."] = "This coding conversation was already deleted or is no longer available.",
        ["Coder-Unterhaltung löschen"] = "Delete coding conversation",
        ["Die gerade aktive Coder-Unterhaltung kann während der Antwortgenerierung nicht gelöscht werden. Bitte warte, bis NOVA fertig ist."] = "The active coding conversation cannot be deleted while a response is being generated. Please wait until NOVA is finished.",
        ["Lokaler Coder"] = "Local coder",
        ["Der Coder darf nur Dateien in diesem Ordner lesen und ändern."] = "The coder can only read and modify files in this folder.",
        ["Wähle eine Projektdatei, um ihren Inhalt anzusehen."] = "Select a project file to preview its contents.",
        ["Vorgeschlagene Dateien zur Prüfung vor dem Schreiben."] = "Review proposed files before writing them.",
        ["Leerer Projektordner: NOVA legt neue Dateien direkt an. Bestehende Dateien bleiben bis zu deiner Bestätigung geschützt; Builds und Webzugriffe fragen vorher nach."] = "Empty project folder: NOVA creates new files directly. Existing files remain protected until you approve changes; builds and web access require confirmation.",
        ["Programmierauftrag per Mikrofon diktieren"] = "Dictate a coding task using your microphone",
        ["Beschreibe das Programm oder die nächste gewünschte Änderung."] = "Describe the program or the next change you want.",
        ["Modellliste aktualisieren"] = "Refresh model list",
        ["Lokalen Ordner oder erreichbaren Server-/NAS-Ordner auswählen; GGUF-Modelle in Unterordnern werden mitgefunden."] = "Select a local or reachable server/NAS folder; GGUF models in subfolders are included.",
        ["Presets wählen ausschließlich ein bereits verfügbares GGUF-Modell; Laufzeit und manuelle Hardwarewerte bleiben unverändert."] = "Presets only select an already available GGUF model; runtime and manual hardware settings remain unchanged.",
        ["ZIPs einlesen"] = "Import ZIPs",
        ["ZIPs in llama-runtimes\\CPU, CUDA oder Vulkan ablegen und hier einlesen. Alternativ llama-server.exe direkt auswählen."] = "Place ZIP files in llama-runtimes\\CPU, CUDA, or Vulkan and import them here. Alternatively, select llama-server.exe directly.",
        ["Backend nicht ausgewählt."] = "No backend selected.",
        ["Für lokale Bildanalyse muss die mmproj-Datei exakt zum ausgewählten multimodalen GGUF-Modell passen. Bekannte NOVA-Modelle verwenden nur ihren hinterlegten passenden Projektor; inkompatible Projektoren werden ignoriert. Research kann Bilder alternativ mit dem separaten Vision-Fallback analysieren."] = "For local image analysis, the mmproj file must match the selected multimodal GGUF model exactly. Known NOVA models only use their configured matching projector; incompatible projectors are ignored. Research can also analyze images with the separate vision fallback.",
        ["Bei ausgewähltem Cloudanbieter werden Chatnachrichten an diesen Anbieter gesendet. Datei-Anhänge und Research-Inhalte erfordern eine separate Bestätigung. Es können Kosten anfallen. API-Schlüssel werden im Windows-Anmeldeinformationsspeicher abgelegt; alternativ kannst du den passenden Schlüssel in .env neben NOVA.exe eintragen."] = "When a cloud provider is selected, chat messages are sent to that provider. File attachments and research content require separate confirmation. Charges may apply. API keys are stored in Windows Credential Manager; alternatively, add the key to the .env file beside NOVA.exe.",
        ["Gilt nur für Dateien innerhalb Dokumente\\NOVA-Workspace. Builds und andere Aktionen fragen weiterhin einzeln nach einer Bestätigung."] = "Applies only to files inside Documents\\NOVA-Workspace. Builds and other actions still require individual confirmation.",
        ["Mikrofonpegel skaliert das ausgewählte Eingangssignal in NOVA; Lautstärke steuert NOVAs Ausgabe. Geräte können unabhängig vom Windows-Standard gewählt werden."] = "Microphone level scales the selected input signal in NOVA; volume controls NOVA's output. Devices can be selected independently of the Windows defaults.",
        ["Lege hier zusätzliche Regeln fest. NOVA sendet sie ausdrücklich als benutzerdefinierte Anweisungen an das Modell."] = "Set additional rules here. NOVA explicitly sends them to the model as custom instructions.",
        ["NOVA wiederholt wichtige Regeln im Systemprompt. System-Sicherheit und die deutsche Antwortsprache (außer bei ausdrücklichem Sprachwunsch) haben Vorrang. Kleine Modelle befolgen Prompts nicht immer zuverlässig."] = "NOVA repeats important rules in the system prompt. System safety and German responses (unless another language is explicitly requested) take priority. Small models may not always follow prompts reliably.",
        ["Automatik priorisiert dedizierte GPUs und nutzt so viele Layer wie der verfügbare VRAM zulässt. Ohne Automatik gilt der feste GPU-Layer-Wert."] = "Automatic mode prioritizes dedicated GPUs and uses as many layers as available VRAM allows. Without it, the fixed GPU-layer value applies.",
        ["Das Denkbudget wird nur an lokale Modelle weitergegeben, die reasoning_budget unterstützen."] = "The reasoning budget is only sent to local models that support reasoning_budget.",
        ["Performance- und Qualitätsprofile für Codeaufgaben."] = "Performance and quality profiles for coding tasks.",
    };

    private static readonly Dictionary<string, string> EnglishToGerman = GermanToEnglish
        .GroupBy(pair => pair.Value, StringComparer.Ordinal)
        .ToDictionary(group => group.Key, group => group.First().Key, StringComparer.Ordinal);

    private static string _language = "de";

    public static void Apply(string? language)
    {
        _language = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "de";
        foreach (Window window in Application.Current.Windows)
            ApplyWindow(window);
    }

    public static void Track(Window window)
    {
        window.Loaded += (_, _) => ApplyWindow(window);
        ApplyWindow(window);
    }

    public static string Translate(string value)
    {
        var translations = _language == "en" ? GermanToEnglish : EnglishToGerman;
        if (translations.TryGetValue(value, out var translated))
            return translated;

        if (_language == "en")
        {
            if (value.StartsWith("Spracheingabe fehlgeschlagen: ", StringComparison.Ordinal))
                return "Voice input failed: " + value["Spracheingabe fehlgeschlagen: ".Length..];
            if (value.StartsWith("Diktat konnte nicht gestartet werden: ", StringComparison.Ordinal))
                return "Could not start dictation: " + value["Diktat konnte nicht gestartet werden: ".Length..];
            if (value.StartsWith("Vosk-Modell wird heruntergeladen: ", StringComparison.Ordinal))
                return "Downloading Vosk model: " + value["Vosk-Modell wird heruntergeladen: ".Length..];
            if (value.StartsWith("Ich höre über „", StringComparison.Ordinal)
                && value.EndsWith("“ zu …", StringComparison.Ordinal))
                return "Listening through “" + value["Ich höre über „".Length..^"“ zu …".Length] + "” …";
        }
        else
        {
            if (value.StartsWith("Voice input failed: ", StringComparison.Ordinal))
                return "Spracheingabe fehlgeschlagen: " + value["Voice input failed: ".Length..];
            if (value.StartsWith("Could not start dictation: ", StringComparison.Ordinal))
                return "Diktat konnte nicht gestartet werden: " + value["Could not start dictation: ".Length..];
        }
        return value;
    }

    private static void ApplyWindow(Window window)
    {
        var pending = new Stack<DependencyObject>();
        pending.Push(window);
        while (pending.TryPop(out var element))
        {
            if (element is FrameworkElement)
            {
                LocalizeProperty(element, FrameworkElement.ToolTipProperty);
                LocalizeProperty(element, FrameworkElement.TagProperty);
            }
            if (element is TextBlock)
                LocalizeProperty(element, TextBlock.TextProperty);
            if (element is ContentControl)
                LocalizeProperty(element, ContentControl.ContentProperty);
            if (element is HeaderedContentControl)
                LocalizeProperty(element, HeaderedContentControl.HeaderProperty);
            if (element is Window)
                LocalizeProperty(element, Window.TitleProperty);

            var children = element is Visual or System.Windows.Media.Media3D.Visual3D
                ? Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(element))
                    .Select(index => VisualTreeHelper.GetChild(element, index))
                : LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>();
            foreach (var child in children)
                pending.Push(child);
        }
    }

    private static void LocalizeProperty(DependencyObject element, DependencyProperty property)
    {
        if (BindingOperations.IsDataBound(element, property))
            return;

        var current = element.GetValue(property) as string;
        if (current is null)
            return;

        Observe(element, property);
        var translated = Translate(current);
        if (!string.Equals(current, translated, StringComparison.Ordinal))
            element.SetValue(property, translated);
    }

    private static void Observe(DependencyObject element, DependencyProperty property)
    {
        var properties = Observed.GetOrCreateValue(element);
        if (!properties.Add(property))
            return;

        var descriptor = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
            property, element.GetType());
        descriptor?.AddValueChanged(element, (_, _) =>
        {
            if (BindingOperations.IsDataBound(element, property))
                return;
            var current = element.GetValue(property) as string;
            if (current is null)
                return;
            var translated = Translate(current);
            if (!string.Equals(current, translated, StringComparison.Ordinal))
                element.SetValue(property, translated);
        });
    }
}
