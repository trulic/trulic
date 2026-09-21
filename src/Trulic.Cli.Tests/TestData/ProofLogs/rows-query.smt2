(declare-const n Int)
(assert (not (=> (and (>= n 0) (<= n 100)) (and (= (* n 2) (+ n n)) (>= (* n 2) n)))))
