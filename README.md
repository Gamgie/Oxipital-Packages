# Oxipital Packages

Les packages Unity du moteur Oxipital, à ajouter dans n'importe quel projet Unity 6 en HDRP :

| Package | Contenu |
|---|---|
| **Oxipital Core** (`Core/`) | Ballet d'orbes en VFX Graph, forces, lumières, mode vie infinie, flux optique, splats, formes d'émetteurs de base |
| **Oxipital Camera** (`Camera/`) | Modes orbital, vaisseau, capteur SOMI et spline, transitions Cinemachine, sortie Spout / Syphon, modes de projection (dôme 180 / 210, dôme warp à une caméra, équirectangulaire, cylindre, salle immersive Room aux dimensions réglables), mires de test par mode, suivi du dôme (ancien rig) |
| **Oxipital Live** (`Live/`) | Pilotage depuis une console réseau (future Golden Oxipital) : serveur WebSocket, valeurs dans les deux sens, ajout et retrait de groupes, presets avec temps d'interpolation, positions pour une vue 3D. Voir [PROTOCOL.md](Live/PROTOCOL.md) |

Ils sont indépendants : on peut installer la caméra sans les particules, et inversement. Live ne dépend d'aucun des
deux : il expose ce qu'il trouve dans la scène.
Le projet de développement (scènes, module Chataigne, TouchDesigner) est [Oxipital-Engine](https://github.com/Gamgie/Oxipital-Engine).

## Ajouter Oxipital à un projet

Prérequis : Unity 6000.3 avec HDRP, et [Git LFS](https://git-lfs.com) installé sur la machine (les modèles et textures sont stockés avec LFS).

1. Ouvrir `Packages/manifest.json` du projet et y ajouter les sources de paquets et les lignes Oxipital :

```json
{
  "scopedRegistries": [
    { "name": "OpenUPM", "url": "https://package.openupm.com", "scopes": ["com.benkuper", "com.pfc.dome-tools"] },
    { "name": "Keijiro", "url": "https://registry.npmjs.com", "scopes": ["jp.keijiro"] }
  ],
  "dependencies": {
    "com.gamgie.oxipital.core": "https://github.com/Gamgie/Oxipital-Packages.git?path=/Core#v1.7.5",
    "com.gamgie.oxipital.camera": "https://github.com/Gamgie/Oxipital-Packages.git?path=/Camera#v1.7.5",
    "com.gamgie.oxipital.live": "https://github.com/Gamgie/Oxipital-Packages.git?path=/Live#v1.9.0",
    "org.nesnausk.gaussian-splatting": "https://github.com/aras-p/UnityGaussianSplatting.git?path=/package",
    "com.pfc.dome-tools": "0.8.1"
  }
}
```

   Les deux dernières lignes sont facultatives : la première pour les splats gaussiens, la seconde pour l'ancien rig de dôme (`DomeCameraRigFollow`). Les modes de projection d'Oxipital Camera (composant `CameraProjection` sur la Main Camera) n'en ont pas besoin.
   Si le fichier a déjà ces sections, ajouter seulement les lignes manquantes.

2. Revenir dans Unity : les packages s'installent tout seuls. Les formes d'émetteurs de base sont copiées dans
   `Assets/StreamingAssets/emitters` au premier lancement (ou via le menu *Oxipital > Installer les émetteurs de base*).
3. Glisser les prefabs **Ballet** (Oxipital Core) et **Cameras** (Oxipital Camera) dans la scène.
4. Pour la console réseau (facultatif) : ajouter le composant *Oxipital > Live Server* sur un objet de la scène. En Play,
   la page de test est sur `http://localhost:9020/console` (ou l'adresse de la machine depuis une autre). Les presets
   sont enregistrés dans `Assets/StreamingAssets/presets`.

## Mettre à jour un projet

Remplacer `#v1.7.5` par la nouvelle version dans les lignes Oxipital du `manifest.json`. Un projet ne change jamais
de version tout seul : un spectacle déjà monté reste figé tant qu'on ne le décide pas.

## Modifier le moteur

Le moteur se développe dans [Oxipital-Engine](https://github.com/Gamgie/Oxipital-Engine), où ce dépôt est un
sous-module (`Oxipital-Packages/`). Voir le CLAUDE.md de chaque dépôt pour les règles et l'ordre des enregistrements.
