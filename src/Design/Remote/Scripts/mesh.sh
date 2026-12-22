# circuitRF: makes a run's mesh on the host, and looks it over there so it need not be copied to be trusted.
#   sh mesh.sh <gmsh> <name>     in the folder that holds model.geo
# model.msh is there only once it is whole. One with something wrong in it is kept as <name> too, for the sender to say what and where.
# The last line says what was found: crf-mesh <tetrahedra> <zero-volume> <inverted> <triangles of no element> <nodes with no position>
rm -f model.msh
"$1" model.geo -3 -v 5 -o making.msh || { x=$?; rm -f making.msh; exit $x; }
mv -f making.msh model.msh
LC_ALL=C; export LC_ALL
"$1" model.msh -save -v 1 -format msh2 -setnumber Mesh.Binary 0 -setnumber Mesh.SaveAll 0 -o model.look.msh >/dev/null 2>&1 || { rm -f model.look.msh; cp model.msh "$2"; echo 'crf-mesh unread'; exit 0; }
found=$(awk '
function key(a, b, c,  t) {
  if (a + 0 > b + 0) { t = a; a = b; b = t }
  if (b + 0 > c + 0) { t = b; b = c; c = t }
  if (a + 0 > b + 0) { t = a; a = b; b = t }
  return a " " b " " c
}
function det3(a, b, c, d, e, f, g, h, i) { return a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g) }
function sq(v) { return v * v }
function edge(a, b) { return sq(X[a] - X[b]) + sq(Y[a] - Y[b]) + sq(Z[a] - Z[b]) }
# The quadratic Jacobian at barycentric point (l0 l1 l2 l3), as the check on the sender has it.
function bent(l0, l1, l2, l3,  k, e, i, j, m, d, w) {
  L[0] = l0; L[1] = l1; L[2] = l2; L[3] = l3
  for (k = 0; k < 40; k++) G[k] = 0
  for (k = 0; k < 4; k++) G[4 * k + k] = 4 * L[k] - 1
  for (e = 0; e < 6; e++) { i = EI[e]; j = EJ[e]; G[4 * (4 + e) + i] = 4 * L[j]; G[4 * (4 + e) + j] = 4 * L[i] }
  for (k = 1; k < 4; k++) JX[k] = JY[k] = JZ[k] = 0
  for (m = 0; m < 10; m++) for (d = 1; d < 4; d++) {
    w = G[4 * m + d] - G[4 * m]
    JX[d] += X[N[m]] * w; JY[d] += Y[N[m]] * w; JZ[d] += Z[N[m]] * w
  }
  return det3(JX[1], JX[2], JX[3], JY[1], JY[2], JY[3], JZ[1], JZ[2], JZ[3])
}
# Whether every mid-edge node is where a straight edge has it: such an element is as good as its corners.
function straight(tol,  e, i, j, m) {
  for (e = 0; e < 6; e++) {
    i = N[EI[e]]; j = N[EJ[e]]; m = N[4 + e]
    if (sq(X[i] + X[j] - 2 * X[m]) + sq(Y[i] + Y[j] - 2 * Y[m]) + sq(Z[i] + Z[j] - 2 * Z[m]) > tol) return 0
  }
  return 1
}
BEGIN { split("0 1 0 0 2 1", a, " "); split("1 2 2 3 3 3", b, " "); for (e = 0; e < 6; e++) { EI[e] = a[e + 1]; EJ[e] = b[e + 1] } }
/^\$/ { part = $1; first = 1; next }
part == "$Nodes" && first { first = 0; next }
part == "$Nodes" { if ($0 ~ /[nN][aA][nN]|[iI][nN][fF]/) { lost++; next } X[$1] = $2 + 0; Y[$1] = $3 + 0; Z[$1] = $4 + 0; next }
part == "$Elements" && first { first = 0; next }
part == "$Elements" {
  o = 4 + $3
  if ($2 == 2 || $2 == 9) { F[key($o, $(o + 1), $(o + 2))]++; next }
  if ($2 != 4 && $2 != 11) next
  tets++
  a0 = $o; b0 = $(o + 1); c0 = $(o + 2); d0 = $(o + 3)
  k = key(a0, b0, c0); if (k in F) delete F[k]
  k = key(a0, b0, d0); if (k in F) delete F[k]
  k = key(a0, c0, d0); if (k in F) delete F[k]
  k = key(b0, c0, d0); if (k in F) delete F[k]
  l = edge(a0, b0); t = edge(a0, c0); if (t > l) l = t; t = edge(a0, d0); if (t > l) l = t
  t = edge(b0, c0); if (t > l) l = t; t = edge(b0, d0); if (t > l) l = t; t = edge(c0, d0); if (t > l) l = t
  floor = 1e-8 * l * sqrt(l)
  v = det3(X[b0] - X[a0], Y[b0] - Y[a0], Z[b0] - Z[a0], X[c0] - X[a0], Y[c0] - Y[a0], Z[c0] - Z[a0], X[d0] - X[a0], Y[d0] - Y[a0], Z[d0] - Z[a0])
  if (l == 0 || (v <= floor && v >= -floor)) { zero++; next }
  if (v < 0) { inverted++; next }
  if ($2 == 11) {
    for (k = 0; k < 10; k++) N[k] = $(o + k)
    if (straight(1e-18 * l)) next
    if (bent(1, 0, 0, 0) <= floor || bent(0, 1, 0, 0) <= floor || bent(0, 0, 1, 0) <= floor || bent(0, 0, 0, 1) <= floor || bent(0.25, 0.25, 0.25, 0.25) <= floor) inverted++
  }
}
END { for (k in F) loose += F[k]; printf "crf-mesh %d %d %d %d %d\n", tets, zero, inverted, loose, lost }' model.look.msh)
rm -f model.look.msh
case "$found" in 'crf-mesh '*' 0 0 0 0') : ;; *) cp model.msh "$2" ;; esac
echo "${found:-crf-mesh unread}"
