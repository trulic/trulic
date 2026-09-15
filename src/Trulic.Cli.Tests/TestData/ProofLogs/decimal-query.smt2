(declare-const a Real)
(declare-const b Real)
(assert (not (=> (and (>= a (- 1000000.0)) (<= a 1000000.0) (>= b (- 1000000.0)) (<= b 1000000.0)) (= (+ a b) (+ b a)))))
