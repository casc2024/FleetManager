(() => {
  'use strict';
  const byId = id => document.getElementById(id);
  const segment = byId('segment');
  const term = byId('term');
  const billing = byId('billing');
  if (!segment || !term || !billing) return;

  const baseMonthlyCents = 110000;
  const dollars = cents => (cents / 100).toLocaleString('en-US', {
    style: 'currency', currency: 'USD', minimumFractionDigits: 2, maximumFractionDigits: 2
  });

  function updatePrice() {
    const years = term.value === '2' ? 2 : 1;
    const annual = billing.value === 'annual';
    let monthlyCents = baseMonthlyCents;
    if (years === 2) monthlyCents = Math.round(monthlyCents * 90 / 100);
    if (annual) monthlyCents = Math.round(monthlyCents * 90 / 100);
    const discount = Math.round((baseMonthlyCents - monthlyCents) * 100 / baseMonthlyCents);

    byId('pricevalue').textContent = dollars(monthlyCents);
    byId('priceunit').textContent = annual ? '/ month equivalent' : '/ month';
    byId('priceinfo').textContent = `${years * 12}-month contract · ${annual ? 'Annual' : 'Monthly'} billing`;
    byId('paymentLabel').textContent = annual ? 'Billed each year' : 'Billed each month';
    byId('paymentAmount').textContent = dollars(monthlyCents * (annual ? 12 : 1));
    byId('contractTotalLabel').textContent = `Total over ${years * 12} months`;
    byId('contractTotal').textContent = dollars(monthlyCents * years * 12);
    byId('discountAmount').textContent = discount ? `${discount}%` : 'Standard price';

    byId('discountDetail').textContent = years === 2 && annual
      ? 'The 10% contract discount and 10% annual billing discount apply sequentially: 19% combined savings.'
      : years === 2 ? 'Includes the 10% discount for a two-year contract.'
      : annual ? 'Includes the 10% discount for annual billing.'
      : 'No contract or annual billing discounts applied.';
    byId('billingDetail').textContent = annual
      ? years === 2 ? 'Two annual payments. The amount billed each year is not the total for the two-year contract.'
        : 'One annual payment for the 12-month contract.'
      : `${years * 12} monthly payments over the selected contract term.`;
    byId('segmentcopy').textContent = segment.selectedIndex
      ? 'Coordinate material supply, plants, contractors and vendors.'
      : 'Coordinate hauling fleets, brokers, drivers and carrier partners.';
  }

  [segment, term, billing].forEach(control => control.addEventListener('change', updatePrice));
  updatePrice();
})();
