# Ludolog

Assistant de jeu pour Windows : détecte les jeux lancés, mesure le temps passé, propose une note en fin de partie et garde l'historique.

## Construire et lancer

Nécessite le SDK .NET 11.

```
dotnet publish -c Release -o dist
dist\Ludolog.exe
```

Quitter Ludolog (clic droit sur l'icône) avant de republier, sinon les fichiers sont verrouillés.

| Commande | Effet |
|---|---|
| `Ludolog.exe` | démarre l'agent si besoin et ouvre la fenêtre |
| `Ludolog.exe --background` | agent seul (utilisé au démarrage de Windows) |
| `Ludolog.exe --ui` | fenêtre seule |
| `Ludolog.exe --quit` | ferme les deux (utilisé par l'installateur) |

## Fonctionnement

- **L'agent** (`src/Agent`) est abonné aux changements de fenêtre active et à la fin des processus des jeux. Aucun balayage périodique ; un minuteur d'une minute ne tourne que pendant une partie, pour sauvegarder la durée.
- **La fenêtre** (`src/UI`, WPF) est un processus séparé, fermé quand on ne s'en sert pas. Les deux partagent la base et se préviennent par messages Windows.
- **La reconnaissance** (`src/Core/GameClassifier.cs`) applique, dans l'ordre : choix de l'utilisateur, logiciels exclus, Steam, Epic, GOG, Java, dossiers de jeux, liste de jeux de Windows, fichiers typiques d'un moteur de jeu. Sinon, la question « est-ce un jeu ? » est posée, au plus 3 fois si elle reste sans réponse.

Règles de mesure :

- le temps compte depuis le lancement du programme, hors mise en veille du PC ;
- les sessions de moins d'une minute sont oubliées ;
- si le jeu se relance aussitôt (petit programme de démarrage), c'est la même session ;
- la note d'un jeu est celle de sa dernière partie notée.

## Données

Par défaut `%LOCALAPPDATA%\Ludolog\ludolog.db` (SQLite). Le dossier se change dans Réglages > Données : la base y est déplacée, sans arrêter l'agent.
Le dossier par défaut garde `location.txt` (l'emplacement choisi) et `error.log`.

Si le dossier choisi devient introuvable, l'agent attend son retour et la fenêtre propose d'en indiquer un autre.

« Exporter… » enregistre l'historique en CSV (une ligne par partie, pour Excel) ou toutes les données en JSON. Les jeux ignorés ne figurent que dans le JSON. Il n'y a pas d'import.

La variable d'environnement `LUDOLOG_DATA` remplace le dossier par défaut, pour tester sans toucher aux vraies données.

## Licence

Copyright (C) 2026 needaname. Ludolog est un logiciel libre, distribué sous [licence GPL version 3](LICENSE) (GPL-3.0-only), sans aucune garantie.
