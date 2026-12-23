package xyz.friendsmc.view;

public final class IdleViewTest {
    public static void main(String[] args) {
        IdleView view = new IdleView();
        assert view.sample(8,0,0,1,2,3,0,0)==8;
        assert view.sample(8,299999,0,1,2,3,0,0)==8;
        assert view.sample(8,300000,0,1,2,3,0,0)==4;
        assert view.sample(8,300001,0,1,2,3,1,0)==8;
        assert view.sample(8,600001,0,1,2,3,1,0)==4;
        assert view.sample(8,600002,7,1,2,3,1,0)==8;
        assert view.sample(8,900002,7,1,2,3,1,0)==4;
        assert view.sample(8,900003,7,2,2,3,1,0)==8;
        assert view.sample(3,1200003,7,2,2,3,1,0)==3;
        System.out.println("PASS idle, movement, rotation, interaction, client cap");
    }
}
