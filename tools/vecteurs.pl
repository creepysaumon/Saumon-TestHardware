#!/usr/bin/perl
# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 CreepySaumon
#
# Recalcule, sans utiliser le code C# de l'application, les valeurs de contrôle de src/Workers/CpuVectors.cs.
#   perl tools/vecteurs.pl          tout, sauf le cas FP64 fusionné
#   perl tools/vecteurs.pl fma64    le cas FP64 fusionné (plusieurs minutes)
# Les cas historiques de la version 0.1.0 ont aussi été recoupés en C++ et avec MPFR à 53 bits de précision.
# Ces valeurs se recopient à la main, après comparaison : un test rouge ne doit jamais les régénérer tout seul.
# Perl calcule en IEEE 754 double ; les arrondis FP32 et fusionnés sont reconstruits ci-dessous à partir de là.
use strict; use warnings; no warnings "portable"; use Digest::SHA qw(sha256_hex);
my $M64 = 0xFFFFFFFFFFFFFFFF; my $M32 = 0xFFFFFFFF;
sub mul { my ($a, $b) = @_; my $r; { use integer; $r = $a * $b; } return $r & $M64 }
sub add { my ($a, $b) = @_; my $r; { use integer; $r = $a + $b; } return $r & $M64 }
sub quo { my ($n, $d) = @_; return ($n - $n % $d) / $d }
sub rotl { my ($v, $n) = @_; return (($v << $n) | ($v >> (64 - $n))) & $M64 }
sub rotl32 { my ($v, $n) = @_; return (($v << $n) | ($v >> (32 - $n))) & $M32 }
sub xorshift { my $x = shift; $x ^= ($x << 13) & $M64; $x ^= $x >> 7; $x ^= ($x << 17) & $M64; return $x }
sub dbits { return unpack("Q", pack("d", shift)) }
sub f32 { return unpack("f", pack("f", shift)) }
sub h { return sprintf("%016X", shift) }

# a + b exactement : somme arrondie et reste.
sub two_sum { my ($a, $b) = @_; my $s = $a + $b; my $t = $s - $a; return ($s, ($a - ($s - $t)) + ($b - $t)) }
sub two_mul { my ($a, $b) = @_; my $p = $a * $b; my $c = 134217729 * $a; my $ah = $c - ($c - $a); my $al = $a - $ah;
  $c = 134217729 * $b; my $bh = $c - ($c - $b); my $bl = $b - $bh; return ($p, (($ah * $bh - $p) + $ah * $bl + $al * $bh) + $al * $bl) }
# Somme arrondie vers l'impair : l'arrondi suivant, plus court, est alors toujours le bon (Boldo et Melquiond).
sub odd_sum { my ($s, $e) = two_sum(@_); if ($e != 0) { my $b = dbits($s); if (!($b & 1)) { $b += (($e > 0) == ($s > 0)) ? 1 : -1; $s = unpack("d", pack("Q", $b)) } } return $s }
sub fma64 { my ($x, $y, $z) = @_; my ($uh, $ul) = two_mul($x, $y); my ($th, $tl) = two_sum($z, $ul); my ($vh, $vl) = two_sum($uh, $th); return $vh + odd_sum($tl, $vl) }
sub fma32 { my ($x, $y, $z) = @_; return f32(odd_sum($x * $y, $z)) } # produit exact : 24 + 24 bits dans 53

sub float_chain { # 10 vecteurs, voies indépendantes, réduction (h * premier) ^ bits dans l'ordre des voies
  my ($lanes, $rounds, $m, $c, $step, $round, $bits) = @_; my $h = 17;
  for my $k (0 .. 9) { for my $j (1 .. $lanes) {
    my $a = $k == 0 ? $round->($j * 1.1) : $round->($round->($j * 1.1) * $round->(1 + $k / 100));
    $a = $round->((1.1, 2.2, 3.3, 4.4)[$j - 1]) if $lanes == 4 && $k == 0;
    $a = (1.1, 2.2, 3.3, 4.4)[$j - 1] * (1, 1.01, 1.02, 1.03, 1.04, 1.05, 1.06, 1.07, 1.08, 1.09)[$k] if $lanes == 4;
    $a = $step->($a, $m, $c) for 1 .. $rounds;
    $h = mul($h, 1099511628211) ^ $bits->($a);
  } }
  return h($h);
}
my $id = sub { $_[0] }; my $f32bits = sub { unpack("L", pack("f", $_[0])) };
if (@ARGV && $ARGV[0] eq "fma64") { print "fp64 fusionné 400000 : ", float_chain(4, 400000, 0.999999, 1.0000003e-3, \&fma64, $id, \&dbits), "\n"; exit }

print "int64-v1 (x, y, z, w puis XOR)\n";
{ my ($x, $y, $z, $w) = (0x123456789ABCDEF, 0xFEDCBA987654321, 88172645463325252, 1); my %stop = map { $_ => 1 } (1, 64, 65, 100000, 350000, 700000);
  for my $i (0 .. 699999) {
    $x = add(mul($x, 6364136223846793005), 1442695040888963407); $y = xorshift($y);
    $z = rotl(add($z, $x), 23) ^ $y; $w = add(mul($w, 0x9E3779B97F4A7C15), $z | 1);
    $w ^= quo($z, ($x >> 40) | 1) if ($i & 63) == 0;
    print "  ", $i + 1, " : ", join(" ", map { h($_) } $x, $y, $z, $w, $x ^ $y ^ $z ^ $w), "\n" if $stop{$i + 1};
  } }
print "int32-v1 (x, y, z, w, retenues, a0, a1, a2, a3)\n";
{ my ($x, $y, $z, $w, $c) = (0x12345678, 0x9ABCDEF1, 2463534242, 1, 0); my @a = (1, 2, 3, 4); my %stop = map { $_ => 1 } (1, 65, 200000, 400000);
  for my $i (0 .. 399999) {
    $x = ($x * 1664525 + 1013904223) & $M32; $y ^= ($y << 13) & $M32; $y ^= $y >> 17; $y ^= ($y << 5) & $M32;
    my $t = ($z + $x) & $M32; $c++ if $t < $z; $z = rotl32($t, 11) ^ $y; $w = ($w * 0x9E3779B1 + ($z | 1)) & $M32;
    $w ^= quo($z, ($x >> 20) | 1) if ($i & 63) == 0;
    $a[0] = ($a[0] * 0xCC9E2D51 + 1) & $M32; $a[1] = (rotl32($a[1], 13) + 0xE6546B64) & $M32;
    $a[2] = (($a[2] ^ ($a[2] >> 15)) * 0x85EBCA6B + 7) & $M32; $a[3] = ($a[3] + (($a[3] << 5) & $M32) + $i) & $M32;
    print "  ", $i + 1, " : ", join(" ", map { sprintf "%08X", $_ } $x, $y, $z, $w, $c, @a), "\n" if $stop{$i + 1};
  } }
print "tri-v1 : ";
{ my $x = 42; my @k = map { $x = xorshift($x) } 1 .. 32768; my $h = 14695981039346656037; $h = mul($h ^ $_, 1099511628211) for sort { $a <=> $b } @k; print h($h), "\n" }
print "source et sha256\n";
{ my $x = 0x9E3779B97F4A7C15; my @b; my @t = map { ord } split //, "eaistnrulo ";
  for my $i (0 .. 262143) { $x = xorshift($x); push @b, (($x & 3) == 0 && $i > 300) ? $b[$i - 1 - (($x >> 8) % 256)] : ($t[($x >> 32) % 11] + ($x >> 62)) & 255 }
  my $s = pack("C*", @b); print "  $_ : ", sha256_hex(substr($s, 0, $_)), "\n" for (0, 1, 55, 56, 63, 64, 65, 119, 120, 127, 128, 129, 4095, 4096, 4097, 65537, 262144) }
print "fp64 séparé 200000 : ", float_chain(4, 200000, 0.999999, 1.0000003e-3, sub { $_[0] * $_[1] + $_[2] }, $id, \&dbits), "\n";
my ($m, $c) = (f32(0.99999), f32(0.0100003));
print "fp32 séparé 50000 : ", float_chain(8, 50000, $m, $c, sub { f32(f32($_[0] * $_[1]) + $_[2]) }, \&f32, $f32bits), "\n";
print "fp32 fusionné 50000 : ", float_chain(8, 50000, $m, $c, \&fma32, \&f32, $f32bits), "\n";
