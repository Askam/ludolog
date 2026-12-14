# Idée : serveur, profils et amis

État : idée à étudier, rien n'est commencé.

## But

- **Profil** : relier les différents PC d'un même utilisateur, pour transférer ses données de l'un à l'autre.
- **Amis** : relier les utilisateurs entre eux, avec une gestion des amis.

## Principe

Le serveur ne sert qu'à faire le lien entre les amis, ou entre les machines d'un même utilisateur. **Il ne stocke pas les données** : l'historique, les notes et les réglages restent sur les PC.

## Pistes écartées pour savoir si l'on joue avec des amis

- **Détecter l'usage du micro** : on peut être en appel sans jouer ensemble, et jouer ensemble sans être en appel.
- **Le demander en fin de partie** : laissé de côté, la question sera reprise avec ce projet.

## Questions ouvertes

- Sans stockage sur le serveur, les deux PC doivent-ils être allumés en même temps pour un transfert ? Sinon, accepte-t-on un dépôt temporaire et chiffré ?
- Le serveur doit tout de même connaître un minimum d'informations (profils, machines, liens d'amitié) : lesquelles, et pendant combien de temps ?
- Comment se connecte-t-on à son profil, et comment le récupère-t-on si on perd son PC ?
- Si les deux PC ont des historiques différents, faut-il les fusionner ou en remplacer un ?
- Que voient les amis, et comment le choisit-on ?
- La page de téléchargement promet aujourd'hui « sans compte » et un historique « jamais envoyé » : le profil reste-t-il facultatif, et que faut-il y changer ?
