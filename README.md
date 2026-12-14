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
| `Ludolog.exe --enable-idle` | active la détection d'inactivité (utilisé par l'installateur) |
| `Ludolog.exe --quit` | ferme les deux (utilisé par l'installateur) |

## Fonctionnement

- **L'agent** (`src/Agent`) est abonné aux changements de fenêtre active et à la fin des processus des jeux. Aucun balayage périodique ; un minuteur d'une minute ne tourne que pendant une partie, pour sauvegarder la durée (et celui de la détection d'inactivité, si elle est activée).
- **La fenêtre** (`src/UI`, WPF) est un processus séparé, fermé quand on ne s'en sert pas. Les deux partagent la base et se préviennent par messages Windows.
- **La reconnaissance** (`src/Core/GameClassifier.cs`) applique, dans l'ordre : choix de l'utilisateur, logiciels exclus, Steam, Epic, GOG, Java, dossiers de jeux, liste de jeux de Windows, fichiers typiques d'un moteur de jeu. Sinon, la question « est-ce un jeu ? » est posée, au plus 3 fois si elle reste sans réponse.

Règles de mesure :

- le temps compte depuis le lancement du programme, hors mise en veille du PC ;
- les sessions de moins d'une minute sont oubliées ;
- si le jeu se relance aussitôt (petit programme de démarrage), c'est la même session ;
- si la détection d'inactivité est activée (elle ne l'est pas par défaut), une absence plus longue que le délai choisi n'est pas comptée, à partir de la dernière action ; ce temps est gardé à part et peut être rétabli, sur le moment ou depuis l'historique ;
- la note d'un jeu est celle de sa dernière partie notée.

### Détection d'inactivité

`src/Agent/IdleMonitor.cs` demande à Windows, toutes les 20 secondes, l'heure de la dernière action au clavier ou à la souris : aucune touche n'est lue, rien n'est intercepté. Les manettes, volants et joysticks (`src/Agent/Controllers.cs`) ne sont écoutés que si clavier et souris sont muets, et seulement jusqu'au premier mouvement.

Le clavier et la souris ne comptent que si le jeu est la fenêtre active. Une manette compte toujours : on peut jouer avec une autre fenêtre active.

Limites : une longue cinématique, un guide lu à côté ou un jeu qui avance seul en arrière-plan peuvent passer pour une absence. En réalité virtuelle (SteamVR, Meta Link), l'inactivité n'est pas détectée.

## Données

Par défaut `%LOCALAPPDATA%\Ludolog\ludolog.db` (SQLite). Le dossier se change dans Réglages > Données : la base y est déplacée, sans arrêter l'agent.
Le dossier par défaut garde `location.txt` (l'emplacement choisi) et `error.log`.

Si le dossier choisi devient introuvable, l'agent attend son retour et la fenêtre propose d'en indiquer un autre.

« Exporter… » enregistre l'historique en CSV (une ligne par partie, pour Excel) ou toutes les données en JSON. Les jeux ignorés ne figurent que dans le JSON. Il n'y a pas d'import.

La variable d'environnement `LUDOLOG_DATA` remplace le dossier par défaut, pour tester sans toucher aux vraies données.

## Licence

Copyright (C) 2026 needaname. Ludolog est un logiciel libre, distribué sous [licence GPL version 3](LICENSE) (GPL-3.0-only), sans aucune garantie.
