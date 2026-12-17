// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Workers;

/// Résultats connus d'avance. Ils viennent de tools/vecteurs.pl, qui ne partage aucun code avec les noyaux, et du calcul
/// C++/MPFR cité dans ce script pour la version 0.1.0. Ils ne valent que pour l'algorithme, la graine, la taille et
/// l'arrondi indiqués : changer un noyau impose un nouvel identifiant et de nouvelles valeurs.
public static class CpuVectors
{
    public static readonly int[] Int64Rounds = [1, 64, 65, 100_000, 350_000, 700_000];
    /// États x, y, z, w après chaque palier.
    public static readonly ulong[] Int64States =
    [
        0x2CE32D2335DF4552, 0x2292800D669161E7, 0xFA124F52AD866FD1, 0x9849CC9E1E450679,
        0x491386392A45462F, 0x58DD41B5CDADC8FE, 0x8D37A15F55E55317, 0xAE61D271F91FDA82,
        0x85CDBCEE90C12892, 0xAEEAC746AD856CEF, 0x8819947B790CEE40, 0xDBD236099AA4867B,
        0xB0854925DF02F88F, 0x7B6D3CCCDCD33DC8, 0x8BF596988BE0AB02, 0xAA26C82F4A366CE7,
        0x32599E9A8FD6491F, 0xC5566C2A256D62FF, 0x59717EE20B4C9CA6, 0x2607AE5C15B25F0D,
        0xDA0BB5B2CEE2484F, 0xD1CEB6612B532465, 0x9344D77CFCAFD769, 0xB462804D0F88C0C2,
    ];

    public static readonly int[] Int32Rounds = [1, 65, 200_000, 400_000];
    /// États x, y, z, w, retenues, puis quatre accumulateurs indépendants.
    public static readonly uint[] Int32States =
    [
        0x75432777, 0x2D3D3640, 0xE09DFE00, 0x7ECBD520, 0x00000001, 0xCC9E2D52, 0xE654AB64, 0x91C35F48, 0x00000084,
        0xE66F77B7, 0x2CBD3E60, 0x6E8C6A23, 0x4627A6AA, 0x0000001B, 0xC9176B92, 0xE654ABA6, 0x191619C1, 0xADC23CA4,
        0x8578D8B8, 0x06C633F4, 0x3CC1B710, 0x8180FF0D, 0x000187C3, 0x980ADF41, 0xD499E2A8, 0x0EC36AEC, 0xE85FD964,
        0x38609AF8, 0x63AA234B, 0x85DD094C, 0xBF07BA56, 0x00030E8A, 0x6582BE81, 0x2762B66A, 0x19DBDF0C, 0x1F8D42C4,
    ];

    public const ulong Sort = 0x6B111511C5326502;                // 32 768 clés, graine 42, ordre non signé
    public const ulong Fp64Separate = 0x029BF416A133B2C6;        // 200 000 tours, produit puis somme arrondis séparément
    public const ulong Fp64Fused = 0xFE109C5258744167;           // 400 000 tours, multiplication-addition fusionnée
    public const ulong Fp32Separate = 0x1FE13CC9C8565748;        // 50 000 tours
    public const ulong Fp32Fused = 0x976DD34950EF4E2E;           // 50 000 tours

    /// SHA-256 des premiers octets de la source historique ; tailles de part et d'autre des limites de bloc.
    public static readonly (int Size, byte[] Hash)[] Sha =
    [
        (0, Hex("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")),
        (1, Hex("50e721e49c013f00c62cf59f2163542a9d8df02464efeb615d31051b0fddc326")),
        (55, Hex("22b92a5f4dfe894722da420a3940e4b2b00762f1b6a7670ff0a851ce5c29c53d")),
        (56, Hex("4474df2680e3c3f3696ac71830fb6dddea80dda18d3af00f8d82a34c28da225e")),
        (63, Hex("b54016dfd9790e0cc9c49aaadcfe10d080336785c4ed60f75797bd505acfa8ae")),
        (64, Hex("960bd60a854faf05c345809deb185677338a84904e039cc879fbd635b45a8ffd")),
        (65, Hex("e3771cf447b68896292c4a3c11a7a030cb537358da5bf8c5bc489d6a45ba82c5")),
        (119, Hex("2c67b8546e527591204438bec03d0be47748e4ac0f44c5f12da7a6b6ecf9a914")),
        (120, Hex("498466e0ca757c73ad4ca74e9938e533f21b77062525a2d6e01d4c9c53d0ced1")),
        (127, Hex("7dc32a43c1cde7d6f79093582817b4f2a5097ecbb7de5ec438400ad632676c31")),
        (128, Hex("37512c133b254004c08d7ad110cbef83a9268cd62f4444aff132e8be756690f1")),
        (129, Hex("86b2bdcd2414cee43ee1f902f1d2052167bb9d72d21cd7c555148a931d3e26eb")),
        (4095, Hex("be5acf48498ff27a2b50f25082da5b158d5f9bbea10e5c7125ea9b701685f37a")),
        (4096, Hex("3c48ce6b08ade41b910907035755a73f59c34facd6afec5228bc2176cf9fc283")),
        (4097, Hex("cbb01f8b8b9f2487fe271699c04a390c08edd2567e08805081142efa7964b2f8")),
        (65537, Hex("10fa9b2c2cabcac7f74649ccdaddbad81a564992b98190acdcbc8dcc5e415882")),
        (262144, Hex("70e18993eb87d2e136f5d9aa8682a064d4f386c925d0195fc9175543a0c06087")),
    ];
    public static byte[] ShaSource => Sha[^1].Hash;

    static byte[] Hex(string s) => Convert.FromHexString(s);
}
