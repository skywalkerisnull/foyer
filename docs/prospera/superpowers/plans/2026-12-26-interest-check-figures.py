"""The figures that InterestCheckerTests and LoanInterestTests expect, worked out apart from the code: stretches of days as exact fractions."""
from datetime import date, timedelta
from fractions import Fraction as F
import math
def half_up(x): return math.floor(x+F(1,2))
RATES=[(date(2026,1,1),F(609,10000)),(date(2026,7,1),F(584,10000))]
def interest(moves_loan, open_loan, moves_off, open_off, a, b, rates=RATES, offset=True):
    """nights a..b-1, by stretches between the days anything changes"""
    cuts={a,b}|{d for d,_ in moves_loan+moves_off if a<d<b}|{d for d,_ in rates if a<d<b}
    cuts=sorted(cuts); tot=F(0)
    for s,e in zip(cuts,cuts[1:]):
        owed=-(open_loan+sum(c for d,c in moves_loan if d<=s))
        off=open_off+sum(c for d,c in moves_off if d<=s) if offset else 0
        rate=[r for d,r in rates if d<=s][-1]
        tot+=F(max(0,owed-off))*rate*(e-s).days/365
    return tot
def run(plant={}, first=date(2026,1,1), months=11, repay=330000, own=0, open_loan=-50000000, open_off=4000000):
    loan=[];off=[(date(2026,m,22),100000) for m in range(1,13)]
    out=[]
    prev=first
    for i in range(months):
        m=2+i; on=date(2026+(m-1)//12,(m-1)%12+1,1)
        kw=dict(plant.get(i,{})); add=kw.pop('add',0); da=kw.pop('da',0); db=kw.pop('db',0); mv=kw.pop('mv',None)
        o=off
        if mv: o=[((d+timedelta(1)) if d==mv else d,c) for d,c in off]
        right=half_up(interest(loan,open_loan,off,open_off,prev+timedelta(own),on+timedelta(own)))
        c=half_up(interest(loan,open_loan,o,open_off,prev+timedelta(own+da),on+timedelta(own+db),**kw))+add
        out.append((c,right)); loan+= [(on,-c),(on,repay)]; prev=on
    return out
def show(n,o): print(n,'charged',[c for c,_ in o]); print('   right',{i:r for i,(c,r) in enumerate(o) if c!=r})
show('right',run())
show('rate634',run({3:dict(rates=[(date(2026,1,1),F(634,10000))])}))
show('cut10jul',run({6:dict(rates=[(date(2026,1,1),F(609,10000)),(date(2026,7,10),F(584,10000))])}))
show('nooffset',run({4:dict(offset=False)}))
show('odd+3.70',run({4:dict(add=370)}))
show('minus one night',run({4:dict(da=1)}))
show('own night',run(own=1))
# one by hand: January, 21 nights at 460,000 then 10 at 459,000, 6.09%
print(F(46000000*21+45900000*10)*609/3650000)
def own_night():
    loan=[];off=[(date(2026,m,22),100000) for m in range(1,13)];prev=date(2026,1,1);out=[]
    for i in range(11):
        m=2+i; on=date(2026,m,1); loan.append((on,330000))
        c=half_up(interest(loan,-50000000,off,4000000,prev+timedelta(1),on+timedelta(1))); out.append(c); loan.append((on,-c)); prev=on
    return out
print('own',own_night())
# a sum of 20,000 put in the offset on 10 May, counted by the bank from 11 May
def big(moved):
    loan=[];prev=date(2026,1,1);out=[]
    for i in range(11):
        on=date(2026,2+i,1)
        off=[(date(2026,5,11 if moved and i==4 else 10),2000000)]
        c=half_up(interest(loan,-50000000,off,4000000,prev,on)); out.append(c); loan+=[(on,-c),(on,330000)]; prev=on
    return out
print('big',big(True)); print('right for May',big(False)[4])
# a car loan: 20,000 at 7.49%, repaid 600 on the 15th, no offset
def car():
    loan=[(date(2026,m,15),60000) for m in range(1,13)];prev=date(2026,1,1);out=[]
    for i in range(6):
        on=date(2026,2+i,1); c=half_up(interest(loan,-2000000,[],0,prev,on,rates=[(date(2026,1,1),F(749,10000))])); out.append(c); loan.append((on,-c)); prev=on
    return out
print('car',car())
show('planted',run({3:dict(rates=[(date(2026,1,1),F(634,10000))]),4:dict(offset=False),7:dict(add=370)}))
# Leap years. The home loan of the others from 1 October 2027, by a bank that divides 2028's nights by 366.
def leap(start=date(2027,10,1), n=9, own=0, use366=lambda i: True):
    rate=[(start,F(609,10000))]; loan=[]; prev=start; out=[]
    off=[(date(2027+(m-1)//12,(m-1)%12+1,22),100000) for m in range(10,25)]
    def part(a,b):
        ny=date(2028,1,1); cut=min(max(ny,a),b)
        # The nights before 1 January by 365, and the others by 366.
        f=lambda x,y: interest(loan,-50000000,off,4000000,x,y,rates=rate) if x<y else F(0)
        return f(a,cut), f(cut,b)
    for i in range(n):
        m=start.month+1+i; on=date(start.year+(m-1)//12,(m-1)%12+1,1)
        if own: loan.append((on,330000))
        x,y=part(prev+timedelta(own),on+timedelta(own))
        c=half_up(x+(y*365/366 if use366(i) else y)); out.append((c,half_up(x+y)))
        loan.append((on,-c))
        if not own: loan.append((on,330000))
        prev=on
    return out
print('leap by 366',leap())
print('leap by 366, two charges',leap(n=5))
print('leap by 365',leap(use366=lambda i: False))
print('leap by 366 with its own night',leap(own=1))
print('leap by 366 but for March',leap(n=12,use366=lambda i: i!=5))
# The demo household's old car loan: 12,000 from 1 June 2025, 1,000 repaid on each 15th and the rest on 1 June 2026.
# 8.99%, and 7.99% from 1 September. September was charged at 8.99%, and February's is 4.35 out.
def old_car():
    S=date(2025,6,1); loan=[]; prev=S; rows=[]
    rates=[(S,F(899,10000)),(date(2025,9,1),F(799,10000))]
    add=lambda k: date(2025+(5+k)//12,(5+k)%12+1,1)
    for k in range(1,13):
        on=add(k); loan.append((prev+timedelta(14),100000))
        right=half_up(interest(loan,-1200000,[],0,prev,on,rates))
        c=half_up(interest(loan,-1200000,[],0,prev,on,rates[:1])) if k==4 else right+(435 if k==9 else 0)
        loan.append((on,-c)); rows.append((str(on),c,right)); prev=on
    ends=[(str(add(k)-timedelta(1)), 1200000-sum(c for d,c in loan if d<add(k))) for k in range(1,13)]
    return rows, 1200000-sum(c for _,c in loan), ends
rows,last,ends=old_car()
print('old car',rows); print('last repayment',last); print('owed at month ends',ends)
# An offset of 50,000 that never moves, on 500,000 at 6.09% from 1 January 2025, not counted from April to September.
def quiet():
    S=date(2025,1,1); loan=[]; prev=S; out=[]
    for i in range(12):
        m=2+i; on=date(2025+(m-1)//12,(m-1)%12+1,1)
        right=half_up(interest(loan,-50000000,[],5000000,prev,on,[(S,F(609,10000))])); c=half_up(interest(loan,-50000000,[],0,prev,on,[(S,F(609,10000))])) if 3<=i<9 else right
        out.append((c,c-right)); loan+=[(on,-c),(on,330000)]; prev=on
    return out
print('quiet offset',[c for c,_ in quiet()],[d for _,d in quiet()],sum(d for _,d in quiet()))
