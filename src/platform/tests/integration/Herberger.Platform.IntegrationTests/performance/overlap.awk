# A batch must fit between observations of the same two live processes. Use the
# end of the first scan and the start of the later scan, not time spent scanning.
$1 == "media" {
    if (NF > 5) {
        print "Observed more than two Platform media processes." > "/dev/stderr"
        excess = 1
    }
    if (NF != 5) {
        pair = ""
        next
    }
    current = $4 " " $5
    if (pair != current) {
        pair = current
        start = $3
    } else if ($2 > start) {
        windowStart[++windows] = start
        windowEnd[windows] = $2
    }
}

$1 == "manager-batch" && NF == 4 && $4 == 10 && $2 > 0 && $3 >= $2 {
    for (i = 1; i <= windows && !observed; i++) {
        if ($2 > windowStart[i] && $3 < windowEnd[i]) observed = 1
    }
}

END {
    if (!observed) {
        print "No successful batch from ten distinct Staff Managers overlapped two live Platform media processes." > "/dev/stderr"
        exit 1
    }
    if (excess) exit 1
    print "Observed ten authenticated Staff Managers during two concurrent Platform media processes."
}
