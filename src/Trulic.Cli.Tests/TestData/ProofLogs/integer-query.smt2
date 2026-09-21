(declare-const x Int)
(assert (not (=> (and (>= x (- 100)) (<= x 100)) (= (* x 2) (+ x x)))))