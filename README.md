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

## Publier une version

1. Augmenter `<Version>` dans `Ludolog.csproj`.
2. Ajouter une partie `## 0.2.0` à `CHANGELOG.md`, avec une ligne `- …` par nouveauté.
3. Pousser sur `main`.

GitHub Actions (`.github/workflows/deploy.yml`) compile l'installateur (.NET inclus), le signe et le met en ligne sur <https://needaname.fr/apps/ludolog/>. Un push sans nouveau numéro ne change rien sur le site.

Secrets du dépôt : `SSH_HOST`, `SSH_USER`, `SSH_PRIVATE_KEY` et `LUDOLOG_SIGNING_KEY`.

L'application n'installe que ce qui est signé avec la clé privée, gardée dans `%USERPROFILE%\.ludolog\cle-de-signature.pem` et dans le secret `LUDOLOG_SIGNING_KEY`. Si elle est perdue, les versions installées refuseront toute mise à jour. `assets/update-key.pem` est sa partie publique.

Pour préparer une version sans la publier : `dotnet run --file tools/release.cs`, résultat dans `release/`. Pour tester sans toucher à la vraie installation : `--test 9.9.9 --out <dossier>` crée un installateur « LudologTest », et `LUDOLOG_UPDATE_URL` remplace l'adresse du site.
