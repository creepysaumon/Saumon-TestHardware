#!/usr/bin/perl
# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 CreepySaumon
#
# Recalcule, sans utiliser le code C# de l'application, les valeurs de contrôle de src/Workers/GpuVectors.cs.
#   perl tools/vecteurs-gpu.pl
# Ces valeurs se recopient à la main, après comparaison : un test rouge ne doit jamais les régénérer tout seul.
# Entiers : arithmétique non signée modulo 2^64 ou 2^32, décalages logiques.
# FP32 : Perl calcule en IEEE 754 double ; produit, somme et FMA binary32 sont reconstruits sans double arrondi
# (produit exact en 53 bits, somme arrondie vers l'impair, comme dans tools/vecteurs.pl).
use strict; use warnings; no warnings "portable";
my $M64 = 0xFFFFFFFFFFFFFFFF; my $M32 = 0xFFFFFFFF;
sub mul { my ($a, $b) = @_; my $r; { use integer; $r = $a * $b; } return $r & $M64 }
sub add { my ($a, $b) = @_; my $r; { use integer; $r = $a + $b; } return $r & $M64 }
sub mul32 { return mul($_[0], $_[1]) & $M32 }
sub add32 { return add($_[0], $_[1]) & $M32 }
sub rotl32 { my ($v, $n) = @_; return (($v << $n) | ($v >> (32 - $n))) & $M32 }
sub h64 { return sprintf("%016X", shift) }
sub h32 { return sprintf("%08X", shift) }
sub f32 { return unpack("f", pack("f", shift)) }
sub fbits { return unpack("L", pack("f", shift)) }
sub ffrom { return unpack("f", pack("L", shift)) }
sub dbits { return unpack("Q", pack("d", shift)) }
sub two_sum { my ($a, $b) = @_; my $s = $a + $b; my $t = $s - $a; return ($s, ($a - ($s - $t)) + ($b - $t)) }
sub odd_sum { my ($s, $e) = two_sum(@_); if ($e != 0) { my $b = dbits($s); if (!($b & 1)) { $b += (($e > 0) == ($s > 0)) ? 1 : -1; $s = unpack("d", pack("Q", $b)) } } return $s }
sub fma32 { my ($x, $y, $z) = @_; return f32(odd_sum($x * $y, $z)) }
sub splitmix { my $z = add(shift, 0x9E3779B97F4A7C15); $z = mul($z ^ ($z >> 30), 0xBF58476D1CE4E5B9); $z = mul($z ^ ($z >> 27), 0x94D049BB133111EB); return $z ^ ($z >> 31) }

print "Motif aléatoire v1 (passe 1) : indice, mot, complément\n";
for my $i (0, 1, 67108863, 67108864, 67108865) {
  my $v = add(0xD6E8FEB86659FD93, mul($i, 0x9E3779B97F4A7C15)); my $w = $v ^ ($v >> 29);
  print "  $i : ", h64($w), " ", h64($w ^ $M64), "\n";
}
print "Motif adresse et graine v1, graine 5EED5EED5EED5EED : indice, mot\n";
for my $i (0, 1, 67108863, 67108864, 536870911, 536870912, 536870913) {
  print "  $i : ", h64(splitmix(add(0x5EED5EED5EED5EED, mul($i, 0x9E3779B97F4A7C15)))), "\n";
}
print "int-v1, graine 12345678, 1000 tours : élément, accumulateur, mot mixte\n";
for my $i (0, 1, 1023, 4095) {
  my ($x, $y, $c) = (0x12345678 ^ mul32($i, 0x9E3779B9), add32($i, 0x7F4A7C15), 0);
  my $acc = (0x12345678 << 32) | $i;
  for (1 .. 1000) {
    $x = rotl32($x, 5) ^ $y; $y = add32(mul32($y, 0x85EBCA6B), $x);
    my $s = add32($x, $y); $c = add32($c, $s < $x ? 1 : 0);
    $acc = add(mul($acc, 0x9E3779B97F4A7C15), $s); $acc ^= $acc >> 31;
    $y ^= (mul($x, $y | 1) >> 32) & $M32;
  }
  print "  $i : ", h64($acc), " ", h64(($c << 32) | ($x ^ $y)), "\n";
}
print "work-v2, 256 tours : graine, voie, résultat\n";
my @k = map { f32($_) } (1.1, 1.2, 1.3, 1.4); my ($m15, $m17, $m19) = map { f32($_) } (1.5, 1.7, 1.9);
my @mul = map { f32($_) } (0.9999, 0.9998, 0.9997, 0.9996); my @inc = map { f32($_) } (0.001, 0.002, 0.003, 0.004);
for my $seed (0, 0xC0FFEE) { for my $lane (0, 1, 511, 1023) {
  my $off = f32(f32($lane) * f32(0.001));
  my @a = map { f32($_ + $off) } @k; my @c = map { f32($_ * $m15) } @a; my @d = map { f32($_ * $m17) } @a; my @e = map { f32($_ * $m19) } @a;
  my @u = ($lane ^ $seed, add32(add32($lane, 77), $seed), add32(mul32($lane, 31), 5), ($lane ^ $M32) ^ mul32($seed, 3));
  for (1 .. 256) {
    for my $j (0 .. 3) { $a[$j] = fma32($a[$j], $mul[0], $inc[0]); $c[$j] = fma32($c[$j], $mul[1], $inc[1]); $d[$j] = fma32($d[$j], $mul[2], $inc[2]); $e[$j] = fma32($e[$j], $mul[3], $inc[3]);
      $u[$j] = add32(mul32($u[$j], 1664525), 1013904223); $u[$j] ^= $u[$j] >> 13; }
  }
  my @h = map { $u[$_] ^ fbits($a[$_]) ^ mul32(fbits($c[$_]), 3) ^ mul32(fbits($d[$_]), 5) ^ mul32(fbits($e[$_]), 7) } 0 .. 3;
  print "  ", h32($seed), " $lane : ", h32($h[0] ^ mul32($h[1], 3) ^ mul32($h[2], 5) ^ mul32($h[3], 7)), "\n";
} }
print "mixed-v1, source adresse et graine 5EED5EED5EED5EED, graine ABCDEF, 16 tours : indice, mot\n";
for my $i (0, 1000, 67108864) {
  my $x = splitmix(add(0x5EED5EED5EED5EED, mul($i, 0x9E3779B97F4A7C15)));
  for (1 .. 16) { $x ^= $x >> 27; $x = mul($x, 0x94D049BB133111EB); $x = add($x, add(0xABCDEF, $i)); }
  print "  $i : ", h64($x), "\n";
}
print "matrix-v1, n = 67, graine 77 : C[0][0], C[66][66], FNV-1a 32 de C ligne par ligne\n";
{ my $n = 67; my $e = sub { my ($seed, $i) = @_; return (splitmix(add($seed, mul($i, 0x9E3779B97F4A7C15))) % 17) - 8 };
  my @A = map { $e->(77, $_) } 0 .. $n * $n - 1; my @B = map { $e->(78, $_) } 0 .. $n * $n - 1; my $h = 0x811C9DC5; my @C;
  for my $r (0 .. $n - 1) { for my $c (0 .. $n - 1) { my $s = 0; $s += $A[$r * $n + $_] * $B[$_ * $n + $c] for 0 .. $n - 1; $C[$r * $n + $c] = $s; $h = mul32($h ^ ($s & $M32), 16777619) } }
  print "  $C[0] $C[$n * $n - 1] ", h32($h), "\n" }
print "FP32 : x, y, z, fma(x, y, z), (x * y arrondi) + z arrondi\n";
for my $t ([0x3F800400, 0x3F7FF800, 0xBF800000], [0x3FC00000, 0x40000000, 0xC0400000], [0x7F7FFFFF, 0x40000000, 0xFF7FFFFF], [0x3EAAAAAB, 0x40400000, 0xBF800000]) {
  my ($x, $y, $z) = map { ffrom($_) } @$t;
  print "  ", join(" ", map { h32($_) } @$t), " : ", h32(fbits(fma32($x, $y, $z))), " ", h32(fbits(f32(f32($x * $y) + $z))), "\n";
}
