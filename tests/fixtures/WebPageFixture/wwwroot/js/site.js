function pageTotal(left, right) {
  const sum = left + right;
  return sum;
}
setInterval(() => { document.title = 'total ' + pageTotal(2, 3); }, 500);
